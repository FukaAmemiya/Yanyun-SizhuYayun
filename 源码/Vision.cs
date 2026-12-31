using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

struct Note
{
    public int Y;
    public bool Hold;
}

// 统一用 1920 × 1080 的游戏画面坐标。客户区两边或上下可以有黑边。
sealed class Vision
{
    public const int Line = 935;
    static readonly int[] X = {334, 538, 750, 1171, 1383, 1587};
    readonly double scale;
    readonly int left, top;
    int dx, dy, stride, firstRow;
    int[] pixels;
    Bitmap source;

    public Vision(int width, int height)
    {
        scale = Math.Min(width / 1920.0, height / 1080.0);
        left = (int)Math.Round((width - scale * 1920) / 2);
        top = (int)Math.Round((height - scale * 1080) / 2);
    }

    public int StartRow { get { return top + (int)(scale * 470); } }

    public void Read(Bitmap image, int row)
    {
        source = image;
        firstRow = row;
        var data = image.LockBits(new Rectangle(Point.Empty, image.Size),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            stride = data.Stride / 4;
            int size = stride * image.Height;
            if (pixels == null || pixels.Length != size) pixels = new int[size];
            Marshal.Copy(data.Scan0, pixels, 0, size);
        }
        finally { image.UnlockBits(data); }
    }

    int Pixel(int x, int y)
    {
        int col = left + (int)((x + dx) * scale + 0.5);
        int row = top + (int)((y + dy) * scale + 0.5) - firstRow;
        return pixels[row * stride + col];
    }

    static int G(int p) { return (p >> 8) & 255; }
    static int Blue(int p) { return (p & 255) - ((p >> 16) & 255); }

    // 六个键帽均为亮底黑字，比较四角与外侧，排除菜单、聊天框和黑屏。
    int Labels(out int score)
    {
        int found = 0;
        score = 0;
        foreach (int x in X)
        {
            int inside = 0, outside = 0;
            for (int d = -1; d <= 1; d += 2)
            {
                inside += G(Pixel(x+d*11, 998)) + G(Pixel(x+d*11, 1020));
                outside += G(Pixel(x+d*18, 1009)) + G(Pixel(x+d*9, 1027));
            }
            if (inside > 390 && inside - outside > 180) found++;
            score += inside - outside;
        }
        return found;
    }

    public bool Align(Bitmap screen)
    {
        if (screen != source) Read(screen, 0);
        int best = 0, bx = 0, by = 0;
        for (dy = -36; dy <= 36; dy++)
            for (dx = -18; dx <= 18; dx++)
            {
                int score;
                if (Labels(out score) < 5) continue;
                score -= 4 * (Math.Abs(dx) + Math.Abs(dy));
                if (score > best) { best = score; bx = dx; by = dy; }
            }
        dx = bx;
        dy = by;
        return best != 0;
    }

    public bool Visible()
    {
        int score;
        return Labels(out score) >= 4;
    }

    // 花瓣、圆环均比底色亮。用底色的蓝红差区分长音，避免误认蓝条末端的小圆。
    int Match(int x, int y, out bool hold)
    {
        hold = false;
        if (G(Pixel(x-6, y-16)) + G(Pixel(x+6, y+16)) < 310) return 0;
        int petals = 0, rim = 0, fill = 0, blue = 0;
        for (int a = -1; a <= 1; a += 2)
            for (int b = -1; b <= 1; b += 2)
            {
                petals += G(Pixel(x+a*6, y+b*16)) + G(Pixel(x+a*16, y+b*6));
                rim += G(Pixel(x+a*31, y+b*30)) + G(Pixel(x+a*6, y+b*43));
                int p = Pixel(x+a*22, y+b*22);
                fill += G(p);
                blue += Blue(p);
            }
        hold = blue > 4 * 25;
        if (petals < 8*178 || rim < 8*143 || fill < 4*76 ||
            petals < fill*2 + 8*22 || rim < fill*2 + 8*7) return 0;
        return petals + rim - fill*2;
    }

    public List<Note> Scan(Bitmap screen, int lane, int topY, int bottomY)
    {
        if (screen != source) Read(screen, 0);
        var notes = new List<Note>();
        int best = 0;
        for (int y = topY; y <= bottomY; y++)
        {
            bool hold;
            int score = Match(X[lane], y, out hold);
            if (score == 0) continue;
            int last = notes.Count - 1;
            var note = new Note { Y = y, Hold = hold };
            if (last < 0 || y - notes[last].Y > 65) notes.Add(note);
            else if (score > best) notes[last] = note;
            else continue;
            best = score;
        }
        return notes;
    }

    public bool Tail(Bitmap screen, int lane, int y)
    {
        if (screen != source) Read(screen, 0);
        int count = 0, contrast = 0;
        for (int j = -6; j <= 6; j += 6)
        {
            // 天空也可能是蓝色，长条内部还应比两边的背景亮。
            int outside = (G(Pixel(X[lane]-39, y+j)) + G(Pixel(X[lane]+39, y+j))) / 2;
            for (int i = -20; i <= 20; i += 10)
            {
                int p = Pixel(X[lane] + i, y + j);
                contrast += G(p) - outside;
                if (Blue(p) >= 20 && (p & 255) >= 56 && G(p) > ((p >> 16) & 255) + 6)
                    count++;
            }
        }
        return count >= 8 && contrast > 15 * 14;
    }
}
