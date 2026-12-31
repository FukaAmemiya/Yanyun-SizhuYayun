using System;
using System.Collections.Generic;

// 时间用毫秒，速度用每毫秒经过的逻辑像素。只保留判定线附近的活动音符。
sealed class Timing
{
    sealed class Track
    {
        public int StartY, Y, Moves;
        public long Start, Seen, Moved;
        public bool Played, Hold;
    }

    readonly List<Track>[] lanes = new List<Track>[6];
    readonly long[] release = new long[6], down = new long[6];
    readonly bool[] held = new bool[6];
    public readonly int[] Hits = new int[6];
    public readonly int Lead;
    double speed = 0.65;

    public Timing(int lead)
    {
        Lead = lead;
        for (int i = 0; i < 6; i++) lanes[i] = new List<Track>();
    }

    // 补上半帧的采样等待。云端显示的网络延迟只占端到端延迟的一部分。
    public int Trigger { get { return Vision.Line - (int)Math.Min(300, (Lead + 8) * speed); } }

    public bool Step(int lane, long now, List<Note> notes, bool blueTail)
    {
        var tracks = lanes[lane];
        tracks.RemoveAll(t => now - t.Seen > 135);
        if (held[lane] && blueTail && now - down[lane] < 15000)
            release[lane] = Math.Max(release[lane], now + 64);
        if (now >= release[lane]) held[lane] = false;

        // 从最靠近判定线的音符开始匹配，保留同一轨的连续短音。
        for (int j = notes.Count - 1; j >= 0; j--)
        {
            Note n = notes[j];
            Track match = null;
            double closest = 58;
            foreach (var t in tracks)
            {
                if (t.Seen == now || n.Y < t.Y - 8) continue;
                // 云端重帧只刷新可见时间，位移仍从上次真正移动时算。
                int distance = n.Y - t.Y;
                double error = distance == 0 ? 0 : Math.Abs(distance - speed * (now - t.Moved));
                if (error < closest) { match = t; closest = error; }
            }
            if (match == null)
            {
                tracks.Add(new Track { StartY = n.Y, Y = n.Y, Start = now, Seen = now, Moved = now, Hold = n.Hold });
                continue;
            }
            int travel = n.Y - match.StartY;
            long elapsed = now - match.Start;
            if (travel >= 45 && elapsed >= 65 && n.Y > match.Y)
            {
                double v = (double)travel / elapsed;
                if (v > 0.08 && v < 4) speed += (v - speed) * 0.28;
            }
            if (n.Y > match.Y) { match.Moved = now; match.Moves++; }
            match.Seen = now;
            match.Y = n.Y;
            match.Hold |= n.Hold;
        }

        // 松键后保留已到线的第二音。遮挡或重帧时只推算已连续下落的目标。
        Track next = null;
        foreach (var t in tracks)
        {
            int travel = t.Y - t.StartY;
            if (t.Played || travel < 15 || now - t.Seen > 64 || t.Y > Vision.Line + 50) continue;
            if (t.Y < Trigger)
            {
                long gap = now - t.Moved;
                if (t.Moves < 3 || travel < 60 || gap > 64 ||
                    t.Y + speed * gap < Trigger) continue;
            }
            if (next == null || t.Y > next.Y) next = t;
        }
        if (next != null)
        {
            if (release[lane] != 0)
            {
                release[lane] = 0;
                held[lane] = false;
                return false;
            }
            next.Played = true;
            down[lane] = now;
            held[lane] = next.Hold;
            release[lane] = now + (next.Hold ? 80 : 32);
            Hits[lane]++;
        }
        if (now < release[lane]) return true;
        release[lane] = 0;
        return false;
    }
}
