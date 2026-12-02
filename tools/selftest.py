# -*- coding: utf-8 -*-
"""功能回归测试：完全事件驱动，绝不调用 update()（避免重入 mainloop）。

用法: python tools/selftest.py
"""

import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

RESULTS = []


def check(name: str, ok: bool, detail: str = "") -> None:
    RESULTS.append((name, ok, detail))
    print(("  PASS  " if ok else "  FAIL  ") + name + ("   " + detail if detail else ""),
          flush=True)


def amp_at(wave, level: float) -> float:
    """把指定音量喂给声波画布，返回主波形的峰谷差（像素）。"""
    wave.set_level(level)
    wave._level_slow = level
    wave._prev = None
    for _ in range(10):
        wave._phase += 0.05
        wave.redraw()
    pts = wave._build(wave.winfo_width(), wave.winfo_height())
    ys = [y for _x, y in pts]
    return max(ys) - min(ys)


def main() -> int:
    import faulthandler

    faulthandler.dump_traceback_later(70, exit=True)

    import theme

    theme.set_scale(1.0)
    import app

    a = app.App(scale=1.0)
    a.cfg["fullscreen"] = False
    a.exit_fullscreen()

    steps = []          # [(延迟毫秒, 函数)]
    state = {}

    def nxt(delay_ms=0):
        """调度下一步。"""
        if not steps:
            finish()
            return
        wait, fn = steps.pop(0)
        a.after(max(wait + delay_ms, 0), fn)

    def finish():
        failed = [r for r in RESULTS if not r[1]]
        print("\n共 %d 项，通过 %d，失败 %d"
              % (len(RESULTS), len(RESULTS) - len(failed), len(failed)), flush=True)
        try:
            a.on_close()
        except Exception:
            pass
        state["code"] = 1 if failed else 0

    # ---------------------------------------------------------------- 步骤
    def step_wait_cal():
        # 等自动标定稳定（含"历史值失效后自愈"的情形），最多 9 秒
        if not (a.engine.auto_calibrated and a.engine.db > 0) and \
                time.monotonic() < state.get("cal_deadline", time.monotonic() + 9.0):
            state.setdefault("cal_deadline", time.monotonic() + 9.0)
            a.after(200, step_wait_cal)
            return
        nxt()

    def step_audio():
        check("音频引擎启动", a.engine.running, a.engine.status)
        check("声压级有读数", a.engine.db >= 0, "%.1f dB" % a.engine.db)
        check("自动标定完成", a.engine.auto_calibrated or a.engine.demo,
              "补偿 %+d dB" % round(a.engine.offset))
        # 现场麦克风会随环境波动，检查稳定后的读数落在可显示量程内
        check("标定后读数在合理区间", 20.0 <= a.engine.db <= 110.0,
              "%.1f dB" % a.engine.db)
        check("削顶检测可用", isinstance(a.engine.clipping, bool),
              "削顶" if a.engine.clipping else "正常")
        nxt()
    def step_duration():
        a.set_duration(30)
        check("设置时长 30 秒", abs(a.timer.duration - 30) < 0.01)
        check("预设按钮高亮", a.preset_buttons[30].kind == "primary")
        nxt()

    def step_target():
        a.set_target(75)
        check("切换目标 75 dB", a.recorder.target == 75.0)
        check("目标标签同步", "75" in a.target_lbl.cget("text"))
        nxt()

    def step_start():
        a.toggle_run()
        check("开始挑战", a.timer.state == "running")
        check("记录器激活", a.recorder.active)
        check("按钮变为暂停", a.start_btn.text == "暂停", a.start_btn.text)
        nxt()

    def step_collect():
        # 采集窗口：分步等到样本攒够（最多 4 秒），避免启动较慢时误判
        if a.recorder._count < 15 and time.monotonic() < state.get(
                "collect_deadline", time.monotonic() + 4.0):
            state.setdefault("collect_deadline", time.monotonic() + 4.0)
            a.after(120, step_collect)
            return
        check("已采集样本", a.recorder._count > 10, "样本 %d" % a.recorder._count)
        check("倒计时在走", a.timer.remaining < 30.0,
              "剩余 %.1f s" % a.timer.remaining)
        check("能量换算有效", 0.0 <= a.engine.level <= 1.0,
              "%.2f" % a.engine.level)
        a.toggle_run()
        state["paused_at"] = a.timer.remaining    # 暂停后再取基准值
        nxt()

    def step_paused():
        check("暂停", a.timer.state == "paused")
        check("暂停时倒计时不走",
              abs(a.timer.remaining - state["paused_at"]) < 0.06,
              "%.2f -> %.2f" % (state["paused_at"], a.timer.remaining))
        check("按钮变为继续", a.start_btn.text == "继续", a.start_btn.text)
        a.toggle_run()
        nxt()

    def step_resume():
        check("继续", a.timer.state == "running")
        a.reset_timer()
        nxt()

    def step_reset():
        check("重置回到待机", a.timer.state == "idle")
        check("重置清零样本", a.recorder._count == 0)
        check("重置按钮禁用报告", not a.report_btn._enabled)
        check("圆环回满", abs(a.timer.remaining - a.timer.duration) < 0.01)
        a.set_target(65)
        a.toggle_run()
        state["finish_deadline"] = time.monotonic() + 3.0
        nxt()

    def step_shorten():
        # 让倒计时迅速结束（主循环下一帧就会触发 _finish）
        if a.timer.state == "running":
            a.timer.remaining = 0.02
        nxt()

    def step_await_finish():
        if a.report is None and time.monotonic() < state.get("finish_deadline", 0):
            a.after(60, step_await_finish)
            return
        check("倒计时结束", a.timer.state == "done", a.timer.state)
        check("生成报告", a.report is not None)
        rep = a.report
        if rep:
            check("报告含平均声压", rep.avg > 0, "%.1f dB" % rep.avg)
            check("报告含峰值", rep.peak >= rep.avg, "%.1f dB" % rep.peak)
            check("得分在 0~100", 0 <= rep.score <= 100, "%d 分" % rep.score)
            check("等级已给出", rep.rank in "SABCD", rep.rank)
            check("分布数据完整", len(rep.histogram) == 14)
            check("达标占比有效", 0.0 <= rep.hit_pct <= 100.0,
                  "%.0f%%" % rep.hit_pct)
        nxt()

    def step_report():
        check("报告浮层已出现", a._overlay is not None and a._overlay.winfo_exists())
        check("查看成绩按钮可用", a.report_btn._enabled)
        a._close_report()
        check("关闭报告", a._overlay is None)
        a.show_report()
        check("重新打开报告", a._overlay is not None)
        a._close_report()
        nxt()

    def step_restart():
        a._restart()
        check("再来一次进入运行态", a.timer.state == "running")
        a.reset_timer()
        a.set_target(65)
        nxt()

    def step_wave():
        low = amp_at(a.wave, 0.0)
        mid = amp_at(a.wave, 0.5)
        high = amp_at(a.wave, 1.0)
        check("振幅随音量放大", high > low * 3,
              "低 %.0f / 中 %.0f / 高 %.0f px" % (low, mid, high))
        check("振幅单调递增", low < mid < high)
        check("静音时几乎平直", low < 0.09 * a.wave.winfo_height(),
              "%.0f px / 画布高 %d px" % (low, a.wave.winfo_height()))
        nxt()

    def step_demo():
        a.engine.demo = True
        a.engine.open()
        check("演示模式可用", a.engine.demo and a.engine.running)
        a.after(500, step_demo_check)

    def step_demo_check():
        vals = [a.engine.db_raw for _ in range(6) if a.engine.poll() is None]
        check("演示模式有读数", a.engine.last_dbfs > -95,
              "%.0f dBFS" % a.engine.last_dbfs)
        check("演示模式声压合理", 30 < a.engine.db_raw < 100,
              "%.1f dB" % a.engine.db_raw)
        nxt()

    def step_device():
        devices = __import__("audio").list_input_devices()
        check("能枚举录音设备", isinstance(devices, list), "%d 个" % len(devices))
        nxt()

    steps += [
        (600, step_wait_cal),        # 等待自动标定（含自愈）完成
        (0, step_audio),
        (0, step_duration),
        (0, step_target),
        (0, step_start),
        (2200, step_collect),
        (300, step_paused),
        (0, step_resume),
        (0, step_reset),
        (100, step_shorten),
        (0, step_await_finish),
        (900, step_report),
        (0, step_restart),
        (0, step_wave),
        (0, step_device),
        (0, step_demo),
    ]

    state["code"] = 1
    a.after(600, nxt)
    a.mainloop()
    return state.get("code", 1)


if __name__ == "__main__":
    raise SystemExit(main())
