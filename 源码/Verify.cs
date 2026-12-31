using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Drawing.Imaging;

class Verify
{
    // 每行对应一张截图，六列为 A S D J K L。负数标记蓝色长按头，绝对值为圆心高度。
    static readonly int[] Empty = new int[0];
    static readonly int[][][] Expected = {
        new[] { new[] { -182 }, Empty, Empty, Empty, Empty, new[] { -361 } },
        new[] { Empty, Empty, Empty, Empty, Empty, new[] { 360 } },
        new[] { new[] { 258 }, new[] { 87, 198, 348, 936 }, new[] { 150, 463 }, Empty, Empty, Empty },
        new[] { new[] { -686, 914 }, Empty, new[] { 863 }, new[] { 807 }, Empty, new[] { 298, 757 } }
    };

    static int failures;

    static void Check(bool ok, string message)
    {
        if (ok) return;
        Console.Error.WriteLine(message);
        failures++;
    }

    static void Test(Bitmap screen, int index)
    {
        string id = "截图 " + (index + 1) + " (" + screen.Width + "×" + screen.Height + ") ";
        var vision = new Vision(screen.Width, screen.Height);
        if (!vision.Align(screen))
        {
            Check(false, id + "未定位到判定圈");
            return;
        }
        for (int lane = 0; lane < 6; lane++)
        {
            string label = id + "ASDJKL"[lane] + " ";
            int[] expected = Expected[index][lane];
            // 忽略顶端只露出一部分的音符。
            int[] found = vision.Scan(screen, lane, 52, 949).OrderBy(n => n.Y)
                .Select(n => n.Hold ? -n.Y : n.Y).ToArray();
            Check(found.Length == expected.Length && found.Zip(expected, (a, b) => Math.Abs(a - b) <= 10).All(x => x),
                label + "期望 [" + string.Join(", ", expected) + "]，识别到 [" + string.Join(", ", found) + "]");
            Check(vision.Tail(screen, lane, 540) == (index == 3 && lane == 0), label + "长条判断错误");
        }
        if (index == 0)
            Check(vision.Tail(screen, 0, 94) && vision.Tail(screen, 5, 248), id + "未识别左右长条");

        // 用运行时的截取范围再走一遍，不接触桌面。
        var live = new Vision(screen.Width, screen.Height);
        var area = new Rectangle(0, live.StartRow, screen.Width, screen.Height - live.StartRow);
        using (var lower = screen.Clone(area, PixelFormat.Format32bppRgb))
        {
            live.Read(lower, area.Top);
            Check(live.Align(lower) && live.Visible(), id + "下半屏定位失败");
            for (int lane = 0; lane < 6; lane++)
            {
                int expected = Expected[index][lane].Count(y => Math.Abs(y) >= 560);
                Check(live.Scan(lower, lane, 560, 985).Count == expected, id + "下半屏识别失败 " + lane);
            }
        }
    }

    // 独立的合成输入，不回放乐曲。模拟云端重帧、同时按键、同轨紧邻短音和长按松键。
    static void Motion(double speed, int frameMs, int lead)
    {
        var timing = new Timing(lead);
        int[] presses = new int[6], ups = new int[6];
        bool[] last = new bool[6];
        string tag = speed + "px/ms  帧间隔 " + frameMs + "ms  提前量 " + lead + "ms  ";
        for (int t = 0; t < 1600 / speed; t += 8)
        {
            int y = 540 + (int)(speed * (t / frameMs * frameMs));
            for (int i = 0; i < 6; i++)
            {
                var notes = new List<Note>();
                if (i == 0 && y - 228 >= 560 && y - 228 <= 985)
                    notes.Add(new Note { Y = y-228, Hold = true });
                if (i == 1 && y - 110 >= 560 && y - 110 <= 985)
                    notes.Add(new Note { Y = y-110 });
                if (i != 4 && y >= 560 && y <= 985) notes.Add(new Note { Y = y });
                if (i == 4) notes.Add(new Note { Y = 910 });
                bool tail = i == 0 && y - 228 >= timing.Trigger - 25 && y - 228 - 400 <= timing.Trigger;
                bool pressed = timing.Step(i, t, notes, tail);
                if (pressed && !last[i])
                {
                    if (presses[i] == 0)
                        Check(Math.Abs(t + lead - 395/speed) < frameMs + 23, tag + "触发时间异常 " + t);
                    presses[i]++;
                }
                if (!pressed && last[i])
                {
                    ups[i]++;
                    if (i == 0 && ups[i] == 2)
                        Check(Math.Abs(t + lead - 1023/speed) < frameMs + 65, tag + "长按释放时间异常 " + t);
                }
                last[i] = pressed;
            }
        }
        Check(presses.SequenceEqual(new int[] {2,2,1,1,0,1}) && presses.SequenceEqual(ups),
            tag + "按下与松开计数 " + string.Join(",", presses) + "  " + string.Join(",", ups));
    }

    static void Stutter(bool hideSecond)
    {
        var timing = new Timing(70);
        var states = new List<bool>();
        for (int t = 0; t <= 300; t += 50)
        {
            int y = 570 + t*3/2;
            var notes = new List<Note>();
            if (y <= 985 && !(hideSecond && t >= 250)) notes.Add(new Note { Y = y });
            if (y + 110 <= 985) notes.Add(new Note { Y = y + 110 });
            states.Add(timing.Step(1, t, notes, false));
        }
        Check(states.SequenceEqual(new[] {false,false,false,true,false,true,false}),
            (hideSecond ? "松键时漏掉已到线的第二音 " : "跳帧时相邻短音未分开 ") + string.Join(",", states));
    }

    static void Dropouts()
    {
        var hold = new Timing(70);
        var tap = new Timing(70);
        var frozen = new Timing(70);
        var tooFar = new Timing(70);
        int onset = -1, end = -1;
        bool last = false;
        for (int t = 0; t <= 608; t += 16)
        {
            var empty = new List<Note>();
            var head = new List<Note> { new Note { Y = 707 + t, Hold = true } };
            bool tail = t >= 144 && t < 480 && (t < 256 || t >= 304);
            bool active = hold.Step(0, t, t <= 240 ? head : empty, tail);
            if (!active && last && end < 0) end = t;
            last = active;

            // 遮挡发生在越线前一帧，之后音符再次出现，仍只能按一次。
            var white = new List<Note> { new Note { Y = 707 + t } };
            bool visible = t <= 144 || (t >= 224 && t <= 272);
            if (tap.Step(1, t, visible ? white : empty, false) && onset < 0) onset = t;
            tooFar.Step(2, t, t <= 80 ? white : empty, false);
            tooFar.Step(3, t, t == 0 ? new List<Note> { new Note { Y = 906 } } : empty, false);

            // 画面在 830 处重复多帧，恢复后只剩一帧可见。
            int y = t < 208 ? 622 + t : (t < 304 ? 830 : 926);
            frozen.Step(3, t, t > 304 ? empty : new List<Note> { new Note { Y = y } }, false);
        }
        Check(hold.Hits[0] == 1 && end >= 480 && end <= 560, "蓝条短暂被遮挡，松键时间 " + end);
        Check(tap.Hits[1] == 1 && onset >= 144 && onset <= 176, "短音过线被遮挡，首次触发 " + onset);
        Check(frozen.Hits[3] == 1, "重帧后跳过判定区，漏按");
        Check(tooFar.Hits[2] == 0, "远离判定线即消失的目标不应触发");
        Check(tooFar.Hits[3] == 0, "只出现一帧的亮点不应触发");

        var repeated = new Timing(70);
        bool continuous = true;
        for (int t = 0; t <= 384; t += 16)
        {
            int y = t < 240 ? 630 + t : (t < 320 ? 870 : 630 + t);
            var notes = new List<Note>();
            if (y <= 985) notes.Add(new Note { Y = y, Hold = true });
            if (!repeated.Step(0, t, notes, t >= 240) && t >= 240) continuous = false;
        }
        Check(continuous && repeated.Hits[0] == 1, "重帧后重复按下同一个蓝色音符");
    }

    // 只在内存中移动采样窗口，让第四张图中同一轨道的短音和长音依次过线。
    static void RealPixels(Bitmap screen)
    {
        var timing = new Timing(70);
        var v = new Vision(screen.Width, screen.Height);
        Check(v.Align(screen), "第四张定位失败");
        bool last = false;
        var edges = new List<int>();
        for (int offset = -72; offset <= 800; offset += 8)
        {
            v.Read(screen, (int)Math.Round(offset * screen.Width / 1920.0));
            var notes = v.Scan(screen, 0, Math.Max(560, offset + 60), 985);
            bool active = timing.Step(0, (offset+72)*2, notes, v.Tail(screen, 0, timing.Trigger - 25));
            if (active != last) edges.Add(offset);
            last = active;
        }
        Check(edges.Count == 4 && Math.Abs(edges[0]+14) < 18 && Math.Abs(edges[1]-2) < 18 &&
            Math.Abs(edges[2]-214) < 18 && Math.Abs(edges[3]-602) < 42,
            "实图短音接长音的按下、松开时机异常 " + string.Join(",", edges));
    }

    static int Main(string[] args)
    {
        if (args.Length != 4)
        {
            Console.Error.WriteLine("请按顺序传入四张演奏截图的路径。");
            return 2;
        }
        for (int i = 0; i < args.Length; i++)
        using (var original = new Bitmap(args[i]))
        using (var scaled = new Bitmap(original, 1280, 720))
        {
            Test(original, i);
            Test(scaled, i);
            if (i == 3) { RealPixels(original); RealPixels(scaled); }
        }
        using (var blank = new Bitmap(1920, 1080))
            Check(!new Vision(blank.Width, blank.Height).Align(blank), "误将黑屏识别为演奏界面");
        foreach (double speed in new[] {0.3, 0.7, 1.2, 1.6})
            foreach (int frame in new[] {16, 33})
                foreach (int lead in new[] {0, 70, 120}) Motion(speed, frame, lead);
        Stutter(false);
        Stutter(true);
        Dropouts();
        Console.WriteLine("原图、720p、下半屏、黑屏、24 种时序、跳帧、遮挡、重帧、实图短音接长按，失败项 " + failures);
        return failures == 0 ? 0 : 1;
    }
}
