using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundWave
{
    /// <summary>录音设备信息。</summary>
    public class DeviceInfo
    {
        public int Index;
        public string Name;
        public override string ToString()
        {
            return (Index + 1) + ". " + Name;
        }
    }

    /// <summary>
    /// winmm waveIn 采集封装。
    /// 用独立线程轮询缓冲区（站内不能有消息泵依赖），
    /// 对外只暴露加锁后的少量标量，UI 线程永不阻塞。
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        // ------------------------------------------------ P/Invoke
        [StructLayout(LayoutKind.Sequential)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WAVEINCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern uint waveInGetDevCapsW(UIntPtr uDeviceID, ref WAVEINCAPS caps, uint cbCaps);
        [DllImport("winmm.dll")]
        static extern uint waveInOpen(out IntPtr hwi, UIntPtr uDeviceID, ref WAVEFORMATEX fmt, IntPtr callback, IntPtr inst, uint flags);
        [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr hwi, IntPtr hdr, uint size);
        [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")] static extern uint waveInStop(IntPtr hwi);
        [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr hwi);

        const uint WAVE_MAPPER = 0xFFFFFFFF;
        const uint WHDR_DONE = 0x00000001;
        const int SAMPLE_RATE = 44100;
        const int BLOCK_FRAMES = 1024;
        const int NBUF = 8;
        const double FULL_SCALE = 32768.0;

        // 标定参数：把"完全安静"的环境定标到 CAL_TARGET_DB
        const double CAL_TARGET_DB = 40.0;
        const double CAL_OFFSET_MIN = 60.0;
        const double CAL_OFFSET_MAX = 130.0;
        const double CAL_FALLBACK_OFFSET = 95.0;
        const int CAL_SAMPLES = 90;          // ~3 秒采样
        const int CAL_SKIP_FRAMES = 10;      // 丢弃启动瞬态
        const double SILENCE_DBFS = -92.0;

        // ------------------------------------------------ 状态
        readonly object _sync = new object();
        readonly object _lock = new object();

        IntPtr _hwi = IntPtr.Zero;
        IntPtr[] _hdrPtr;
        byte[][] _buf;
        GCHandle[] _hdrHandle;
        GCHandle[] _bufHandle;
        Thread _thread;
        volatile bool _running;
        volatile bool _stop;

        // 采样结果（加锁读写）
        double _db = 0, _dbRaw = 0, _peakDb = 0, _lastDbfs = -100;
        float _level = 0;
        double _offset = 100;
        volatile bool _clipping;

        // 波形（示波器用）
        float[] _wave = new float[1024];
        readonly object _waveLock = new object();

        // 自动标定
        bool _autoCalibrate = true;
        bool _autoCalibrated = true;
        bool _needsRecal;
        readonly List<double> _calSamples = new List<double>();
        int _calTicks, _recTicks, _outOfRange;

        public int DeviceIndex = -1;      // -1 = 系统默认
        public bool IsDemo;
        public string Status = "未启动";
        public string Note = "";
        public bool Running { get { return _running; } }
        public bool AutoCalibrated { get { lock (_sync) return _autoCalibrated; } }
        public bool Clipping { get { return _clipping; } }
        public int SampleRate { get { return SAMPLE_RATE; } }

        public double Db { get { lock (_lock) return _db; } }
        public double PeakDb { get { lock (_lock) return _peakDb; } }
        public double LastDbfs { get { lock (_lock) return _lastDbfs; } }
        public float Level { get { lock (_lock) return _level; } }

        public double Offset
        {
            get { lock (_lock) return _offset; }
            set { lock (_lock) _offset = value; }
        }

        public void SetDemo(bool demo) { IsDemo = demo; }

        public void SetAutoCalibrate(bool on)
        {
            lock (_sync) _autoCalibrate = on;
            lock (_sync) _autoCalibrated = !on;
        }

        public void CopyWave(float[] dest)
        {
            lock (_waveLock)
            {
                int n = Math.Min(dest.Length, _wave.Length);
                Array.Copy(_wave, 0, dest, 0, n);
            }
        }

        public float[] TakeWave()
        {
            lock (_waveLock)
            {
                float[] copy = new float[1024];
                Array.Copy(_wave, copy, 1024);
                return copy;
            }
        }

        // ------------------------------------------------ 设备枚举
        public static List<DeviceInfo> ListDevices()
        {
            List<DeviceInfo> list = new List<DeviceInfo>();
            uint n = waveInGetNumDevs();
            for (int i = 0; i < n; i++)
            {
                WAVEINCAPS caps = new WAVEINCAPS();
                if (waveInGetDevCapsW((UIntPtr)(uint)i, ref caps, (uint)Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                {
                    DeviceInfo d = new DeviceInfo();
                    d.Index = i;
                    d.Name = caps.szPname;
                    list.Add(d);
                }
            }
            return list;
        }

        /// <summary>快速探测某设备的峰值电平（dBFS）；失败返回 NaN。</summary>
        public static double ProbeDevice(int index, int ms)
        {
            AudioEngine e = new AudioEngine();
            e.DeviceIndex = index;
            e.SetAutoCalibrate(false);
            if (!e.Open()) { e.Close(); return double.NaN; }
            double peak = -100;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                Thread.Sleep(15);
                double p = e.ProbePeakDbfs;
                if (p > peak) peak = p;
            }
            e.Close();
            return peak;
        }

        /// <summary>最近一个缓冲块的峰值（dBFS），供设备探测使用。</summary>
        public double ProbePeakDbfs
        {
            get { lock (_lock) return _probePeak; }
        }
        double _probePeak = -100;

        // ------------------------------------------------ 打开/关闭
        public bool Open()
        {
            Close();
            lock (_lock)
            {
                _db = _dbRaw = _peakDb = 0;
                _level = 0;
                _lastDbfs = -100;
            }
            lock (_sync)
            {
                _calSamples.Clear();
                _calTicks = _recTicks = _outOfRange = 0;
                _autoCalibrated = !_autoCalibrate;
                _needsRecal = false;
            }

            if (!IsDemo)
            {
                List<int> candidates = new List<int>();
                if (DeviceIndex >= 0)
                {
                    candidates.Add(DeviceIndex);
                }
                else
                {
                    // 默认设备常常是几乎无声的内置阵列，先探测各设备
                    int best = -1; double bestPeak = -100;
                    foreach (DeviceInfo d in ListDevices())
                    {
                        double p = ProbeDevice(d.Index, 220);
                        if (double.IsNaN(p)) continue;
                        if (p > -85 && p > bestPeak) { best = d.Index; bestPeak = p; }
                    }
                    if (best >= 0)
                    {
                        candidates.Add(best);
                        Note = "自动选中信号最强设备 (#" + (best + 1) + ", 峰值 " + bestPeak.ToString("0") + " dBFS)";
                        if (bestPeak > -6)
                            Note += "；输入接近满幅，建议在系统声音设置里调低麦克风音量";
                    }
                    candidates.Add(-1);   // 兜底系统默认
                }

                foreach (int dev in candidates)
                {
                    if (OpenDevice(dev)) return true;
                }
            }

            IsDemo = true;
            Status = "演示模式（未接入麦克风）";
            StartThread(true);
            return false;
        }

        bool OpenDevice(int dev)
        {
            WAVEFORMATEX fmt = new WAVEFORMATEX();
            fmt.wFormatTag = 1;
            fmt.nChannels = 1;
            fmt.nSamplesPerSec = SAMPLE_RATE;
            fmt.wBitsPerSample = 16;
            fmt.nBlockAlign = (ushort)(fmt.nChannels * fmt.wBitsPerSample / 8);
            fmt.nAvgBytesPerSec = fmt.nSamplesPerSec * fmt.nBlockAlign;
            fmt.cbSize = 0;

            IntPtr hwi;
            uint rc = waveInOpen(out hwi, dev < 0 ? new UIntPtr(WAVE_MAPPER) : new UIntPtr((uint)dev),
                                 ref fmt, IntPtr.Zero, IntPtr.Zero, 0);
            if (rc != 0) return false;

            int size = BLOCK_FRAMES * 2;
            _hdrPtr = new IntPtr[NBUF];
            _buf = new byte[NBUF][];
            _hdrHandle = new GCHandle[NBUF];
            _bufHandle = new GCHandle[NBUF];
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));

            for (int i = 0; i < NBUF; i++)
            {
                _buf[i] = new byte[size];
                WAVEHDR h = new WAVEHDR();
                _bufHandle[i] = GCHandle.Alloc(_buf[i], GCHandleType.Pinned);
                h.lpData = _bufHandle[i].AddrOfPinnedObject();
                h.dwBufferLength = (uint)size;
                _hdrHandle[i] = GCHandle.Alloc(h, GCHandleType.Pinned);
                _hdrPtr[i] = _hdrHandle[i].AddrOfPinnedObject();
                waveInPrepareHeader(hwi, _hdrPtr[i], (uint)hdrSize);
                waveInAddBuffer(hwi, _hdrPtr[i], (uint)hdrSize);
            }

            if (waveInStart(hwi) != 0)
            {
                CleanupHandles(hwi);
                return false;
            }

            _hwi = hwi;
            DeviceIndex = dev;
            Status = "麦克风 " + (dev < 0 ? "默认" : "#" + (dev + 1)) + " · 44100 Hz";
            StartThread(false);
            return true;
        }

        void StartThread(bool demo)
        {
            _stop = false;
            _running = true;
            IsDemo = demo;
            _thread = new Thread(delegate () { Loop(); });
            _thread.IsBackground = true;
            _thread.Priority = ThreadPriority.AboveNormal;
            _thread.Name = "audio-capture";
            _thread.Start();
        }

        public void Close()
        {
            _stop = true;
            Thread t = _thread;
            if (t != null && t.IsAlive)
            {
                if (!t.Join(600)) { /* 保底不阻塞 UI */ }
            }
            _thread = null;
            _running = false;

            if (_hwi != IntPtr.Zero)
            {
                try
                {
                    waveInStop(_hwi);
                    waveInReset(_hwi);
                    Thread.Sleep(30);
                }
                catch (Exception) { }
                CleanupHandles(_hwi);
                _hwi = IntPtr.Zero;
            }
        }

        void CleanupHandles(IntPtr hwi)
        {
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            if (_hdrPtr != null)
            {
                for (int i = 0; i < _hdrPtr.Length; i++)
                {
                    if (_hdrPtr[i] != IntPtr.Zero)
                    {
                        try { waveInUnprepareHeader(hwi, _hdrPtr[i], (uint)hdrSize); }
                        catch (Exception) { }
                    }
                }
            }
            try { waveInClose(hwi); } catch (Exception) { }

            if (_hdrHandle != null)
                foreach (GCHandle g in _hdrHandle) if (g.IsAllocated) g.Free();
            if (_bufHandle != null)
                foreach (GCHandle g in _bufHandle) if (g.IsAllocated) g.Free();
            _hdrPtr = null; _hdrHandle = null; _bufHandle = null; _buf = null;
        }

        // ------------------------------------------------ 采集循环
        void Loop()
        {
            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            Stopwatch clock = Stopwatch.StartNew();

            while (!_stop)
            {
                if (!IsDemo && _hwi != IntPtr.Zero)
                {
                    for (int i = 0; i < NBUF; i++)
                    {
                        if (_hdrPtr == null) break;
                        WAVEHDR h = (WAVEHDR)Marshal.PtrToStructure(_hdrPtr[i], typeof(WAVEHDR));
                        if ((h.dwFlags & WHDR_DONE) == 0) continue;
                        if (h.dwBytesRecorded > 0)
                            ProcessBlock(_buf[i], (int)h.dwBytesRecorded);
                        h.dwFlags &= ~WHDR_DONE;
                        h.dwBytesRecorded = 0;
                        Marshal.StructureToPtr(h, _hdrPtr[i], false);
                        waveInAddBuffer(_hwi, _hdrPtr[i], (uint)hdrSize);
                    }
                    // 缓冲区 ~23ms 一块，轮询间隔 12ms 足够，同时显著降低空转
                    Thread.Sleep(12);
                }
                else
                {
                    // 演示模式：固定 30ms 一帧
                    Thread.Sleep(30);
                    DemoBlock(clock.Elapsed.TotalSeconds);
                }
            }
        }

        void ProcessBlock(byte[] data, int bytes)
        {
            int count = bytes / 2;
            if (count <= 0) return;

            double sumSq = 0;
            short peak = 0;
            float[] local = null;
            if (LocalWave) local = new float[count];

            for (int i = 0; i < count; i++)
            {
                short s = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
                sumSq += (double)s * s;
                int a = s < 0 ? -s : s;
                if (a > peak) peak = (short)a;
                if (local != null) local[i] = s / (float)FULL_SCALE;
            }

            double rms = Math.Sqrt(sumSq / count);
            double dbfs = rms > 1e-9 ? 20.0 * Math.Log10(rms / FULL_SCALE) : -100.0;
            double peakDbfs = peak > 0 ? 20.0 * Math.Log10(peak / FULL_SCALE) : -100.0;
            Apply(dbfs, peakDbfs > -1.0, local);
        }

        const bool LocalWave = true;

        void Apply(double dbfs, bool clipping, float[] wave)
        {
            bool calibrating;
            bool needsRecal;
            lock (_sync)
            {
                _lastDbfs = dbfs;
                _probePeak = _probePeak > dbfs ? _probePeak : dbfs;
                _clipping = clipping;

                // -------- 自动标定 --------
                if (!_autoCalibrated)
                {
                    _calTicks++;
                    if (_calTicks > CAL_SKIP_FRAMES && dbfs > SILENCE_DBFS) _calSamples.Add(dbfs);
                    if (_calSamples.Count >= CAL_SAMPLES)
                    {
                        _calSamples.Sort();
                        // 取最安静的一小段作为底噪（对偶发说话/关门更稳），
                        // 目标把安静环境定标到 40 dB。
                        double floor = _calSamples[(int)(_calSamples.Count * 0.10)];
                        _offset = Clamp(CAL_TARGET_DB - floor, CAL_OFFSET_MIN, CAL_OFFSET_MAX);
                        _autoCalibrated = true;
                        _needsRecal = _offset >= 150;
                        _calSamples.Clear();
                    }
                    else if (_calTicks >= CAL_SAMPLES + 60)
                    {
                        _offset = CAL_FALLBACK_OFFSET;
                        _autoCalibrated = true;
                        _needsRecal = true;
                        _calSamples.Clear();
                    }
                }
                if (_autoCalibrated && _needsRecal)
                {
                    if (dbfs > SILENCE_DBFS) _recTicks++;
                    if (_recTicks >= 25)
                    {
                        _autoCalibrated = false;
                        _needsRecal = false;
                        _recTicks = 0; _calTicks = 0;
                        _calSamples.Clear();
                    }
                }
                calibrating = !_autoCalibrated;
                needsRecal = _needsRecal;

                if (wave != null) StoreWave(wave);

                if (calibrating || dbfs <= SILENCE_DBFS)
                {
                    _db = _dbRaw = 0;
                    _level = 0;
                    if (_peakDb > 0) _peakDb = Math.Max(0, _peakDb - 0.6);
                    return;
                }

                double db = dbfs + _offset;
                if (db < 0) db = 0;
                if (db > 120) db = 120;
                _dbRaw = db;

                // 读数长期异常 -> 自愈重标
                if (db > 95.0 || db < 22.0) _outOfRange++; else _outOfRange = 0;
                if (_outOfRange >= 30)
                {
                    _outOfRange = 0;
                    _autoCalibrated = false;
                    _calTicks = 0;
                    _calSamples.Clear();
                }

                double alpha = db > _db ? 0.6 : 0.18;
                _db += (db - _db) * alpha;
                _peakDb = Math.Max(_db, _peakDb - 0.3);
                float lv = (float)((_db - 35.0) / 55.0);
                _level = lv < 0 ? 0 : (lv > 1 ? 1 : lv);
            }
        }

        void StoreWave(float[] src)
        {
            lock (_waveLock)
            {
                int n = src.Length;
                if (n >= _wave.Length)
                    Array.Copy(src, n - _wave.Length, _wave, 0, _wave.Length);
                else
                {
                    Array.Copy(_wave, n, _wave, 0, _wave.Length - n);
                    Array.Copy(src, 0, _wave, _wave.Length - n, n);
                }
            }
        }

        static double Clamp(double v, double lo, double hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        // ------------------------------------------------ 演示模式
        double _demoT;

        void DemoBlock(double t)
        {
            double dt = Math.Min(0.2, Math.Max(0.0, t - _demoT));
            _demoT = t;
            double baseDb = 52.0 + 7.0 * Math.Sin(t * 0.31) + 3.5 * Math.Sin(t * 0.13 + 1.1);
            double phase = (t * 0.16) % 1.0;
            double burst = phase < 0.35 ? 30.0 * Math.Pow(Math.Sin(Math.PI * Math.Min(1, phase / 0.35)), 1.2) : 0;
            double targetDb = Math.Max(35, Math.Min(95, baseDb + burst));

            double offset;
            lock (_lock) offset = _offset;
            double amp = Math.Pow(10.0, (targetDb - offset) / 20.0);
            int n = 1323;                    // ~30ms @44.1k
            float[] wave = new float[n];
            short[] pcm = new short[n];
            double[] freqs = { 170, 390, 720, 1310 };
            double[] amps = { 0.5, 0.3, 0.16, 0.07 };
            for (int i = 0; i < n; i++)
            {
                double tt = t + i / (double)SAMPLE_RATE;
                double v = 0;
                for (int k = 0; k < freqs.Length; k++)
                    v += amps[k] * Math.Sin(2 * Math.PI * freqs[k] * tt);
                v *= 1.0 + 0.3 * Math.Sin(2 * Math.PI * 3.1 * tt);
                v *= amp;
                if (v > 1) v = 1; if (v < -1) v = -1;
                pcm[i] = (short)(v * 32000);
                wave[i] = (float)v;
            }
            Apply(targetDb + (_db - _db > 0 ? 0 : 0), false, wave);
            if (_demoT > 0) { }
        }

        public void Dispose() { Close(); }
    }
}
