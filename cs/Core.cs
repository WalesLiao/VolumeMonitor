using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SoundWave
{
    /// <summary>倒计时器。</summary>
    public sealed class Countdown
    {
        public double Duration = 60;      // 设定时长（秒）
        public double Remaining = 60;
        public string State = "idle";     // idle | running | paused | done
        Stopwatch _sw = new Stopwatch();
        double _markRemaining;

        public void SetDuration(double seconds)
        {
            Duration = Math.Max(1, seconds);
            if (State == "idle" || State == "done") Reset();
        }

        public void Start()
        {
            if (State == "done" || Remaining <= 0) Remaining = Duration;
            _markRemaining = Remaining;
            _sw.Reset();
            _sw.Start();
            State = "running";
        }

        public void Pause()
        {
            if (State != "running") return;
            Tick();
            State = "paused";
            _sw.Stop();
        }

        public void Resume()
        {
            if (State != "paused") return;
            _markRemaining = Remaining;
            _sw.Reset();
            _sw.Start();
            State = "running";
        }

        public void Reset()
        {
            _sw.Reset();
            Remaining = Duration;
            State = "idle";
        }

        /// <summary>推进计时；返回本次是否刚好结束。</summary>
        public bool Tick()
        {
            if (State != "running") return false;
            double dt = _sw.Elapsed.TotalSeconds;
            _sw.Reset();
            _sw.Start();
            Remaining = Math.Max(0, Remaining - dt);
            if (Remaining <= 0)
            {
                State = "done";
                _sw.Stop();
                return true;
            }
            return false;
        }

        public float Progress
        {
            get
            {
                if (Duration <= 0) return 0;
                double p = 1.0 - Remaining / Duration;
                return (float)(p < 0 ? 0 : (p > 1 ? 1 : p));
            }
        }

        public string Clock()
        {
            int total = State == "done" ? 0 : (int)Math.Ceiling(Remaining);
            return (total / 60).ToString("00") + ":" + (total % 60).ToString("00");
        }
    }

    /// <summary>一次挑战的统计结果。</summary>
    public sealed class Report
    {
        public double Duration;
        public int Samples;
        public double Avg;
        public double Peak;
        public double Target = 65;
        public double HitPct;
        public double Energy;
        public int Score;
        public string Rank = "D";
        public double[] Histogram = new double[14];   // 30 起每 5dB 一格

        public string Grade()
        {
            if (Avg >= 80) return "震耳欲聋";
            if (Avg >= 70) return "气势如虹";
            if (Avg >= 60) return "书声琅琅";
            if (Avg >= 50) return "渐入佳境";
            return "还能再响亮些";
        }

        public static string RankOf(int score)
        {
            if (score >= 90) return "S";
            if (score >= 78) return "A";
            if (score >= 64) return "B";
            if (score >= 48) return "C";
            return "D";
        }
    }

    /// <summary>挑战期间的采样与计分。声音越大越好。</summary>
    public sealed class Recorder
    {
        public double Target = 65;
        public bool Active;
        double _sum, _max, _energy;
        int _count, _hit, _streak, _bestStreak;
        readonly int[] _bins = new int[14];

        public void Reset()
        {
            Active = false;
            _sum = _max = _energy = 0;
            _count = _hit = _streak = _bestStreak = 0;
            Array.Clear(_bins, 0, _bins.Length);
        }

        public void Start()
        {
            Reset();
            Active = true;
        }

        public void Stop() { Active = false; }

        public void Feed(double db)
        {
            if (!Active) return;
            _count++;
            _sum += db;
            if (db > _max) _max = db;
            _energy += Theme.EnergyOf(db);
            if (db >= Target) { _hit++; _streak++; if (_streak > _bestStreak) _bestStreak = _streak; }
            else _streak = 0;
            int idx = (int)((db - 30.0) / 5.0);
            if (idx < 0) idx = 0;
            if (idx > 13) idx = 13;
            _bins[idx]++;
        }

        public int Count { get { return _count; } }
        public double LiveAvg { get { return _count > 0 ? _sum / _count : 0; } }
        public double LivePeak { get { return _max; } }
        public int BestStreak { get { return _bestStreak; } }

        public double LiveEnergy { get { return _count > 0 ? _energy / _count : 0; } }
        public double HitPct { get { return _count > 0 ? _hit * 100.0 / _count : 0; } }

        public int LiveScore
        {
            get
            {
                if (_count == 0) return 0;
                double s = LiveEnergy * 70.0 + (_hit * 100.0 / _count) * 0.30;
                if (s > 100) s = 100;
                return (int)Math.Round(s);
            }
        }

        public Report Build(double duration)
        {
            int c = Math.Max(1, _count);
            Report r = new Report();
            r.Duration = duration;
            r.Samples = _count;
            r.Avg = _count > 0 ? _sum / _count : 0;
            r.Peak = _max;
            r.Target = Target;
            r.HitPct = _count > 0 ? _hit * 100.0 / _count : 0;
            r.Energy = _count > 0 ? _energy / _count : 0;
            double score = r.Energy * 70.0 + r.HitPct * 0.30;
            if (score > 100) score = 100;
            r.Score = (int)Math.Round(score);
            r.Rank = Report.RankOf(r.Score);
            for (int i = 0; i < 14; i++) r.Histogram[i] = (double)_bins[i] / c;
            return r;
        }
    }
}
