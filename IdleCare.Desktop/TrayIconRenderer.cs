namespace IdleCare.Desktop;

// Shared by the settings preview and the native tray. No dispatcher, fonts or
// system drawing framework are required by the background process.
internal static class TrayIconRenderer
{
    // Rounded strokes on a 4 x 8 grid remain legible below normal UI font sizes.
    private static readonly Dictionary<char, (double X, double Y)[][]> Strokes = new()
    {
        ['0'] = [[(0,2),(0.5,.6),(1.5,0),(2.5,0),(3.5,.6),(4,2),(4,6),(3.5,7.4),(2.5,8),(1.5,8),(.5,7.4),(0,6),(0,2)]],
        ['1'] = [[(.3,1.6),(2.4,0),(2.4,8)],[(.6,8),(4,8)]],
        ['2'] = [[(0,1.6),(.5,.5),(1.5,0),(2.7,0),(3.7,.6),(4,1.6),(3.9,2.6),(3.2,3.6),(.4,6.7),(0,8),(4,8)]],
        ['3'] = [[(0,.7),(1.4,0),(2.8,0),(3.8,.7),(4,2),(3.6,3.3),(2.4,3.9),(1.6,3.9)],
            [(2.4,3.9),(3.7,4.6),(4,5.8),(3.7,7.2),(2.6,8),(1.2,8),(0,7.3)]],
        ['4'] = [[(3.1,8),(3.1,0),(0,5.3),(4,5.3)]],
        ['5'] = [[(4,0),(.2,0),(0,3.7),(1.3,3.2),(2.7,3.2),(3.7,3.9),(4,5),(4,6.2),(3.6,7.4),(2.6,8),(1.2,8),(.3,7.4),(0,6.7)]],
        ['6'] = [[(3.7,.8),(2.8,0),(1.5,0),(.4,.8),(0,2.7),(0,6.1),(.45,7.5),(1.45,8),(2.65,8),(3.7,7.3),(4,5.8),(3.65,4.2),(2.7,3.5),(1.4,3.5),(0,4.5)]],
        ['7'] = [[(0,0),(4,0),(1,8)]],
        ['8'] = [[(1.4,3.9),(.25,2.9),(.2,1.1),(1.2,0),(2.8,0),(3.8,1.1),(3.75,2.9),(2.6,3.9),(1.4,3.9),
            (.15,5),(0,6.5),(.45,7.45),(1.35,8),(2.65,8),(3.55,7.45),(4,6.5),(3.85,5),(2.6,3.9)]],
        ['9'] = [[(.3,7.2),(1.2,8),(2.5,8),(3.6,7.2),(4,5.3),(4,1.9),(3.55,.5),(2.55,0),(1.35,0),(.3,.7),(0,2.2),(.35,3.8),(1.3,4.5),(2.6,4.5),(4,3.5)]],
        ['H'] = [[(0,0),(0,8)],[(0,4),(4,4)],[(4,0),(4,8)]],
        ['D'] = [[(0,0),(0,8),(2.2,8),(3.6,7),(4,5.5),(4,2.5),(3.6,1),(2.2,0),(0,0)]],
        ['<'] = [[(4,1),(.4,4),(4,7)]],
        ['?'] = [[(0,1.5),(.5,.5),(1.5,0),(2.5,0),(3.6,.5),(4,1.5),(3.8,2.8),(2,4.5),(2,5)],[(2,8),(2,8)]],
        ['!'] = [[(2,0),(2,5)],[(2,8),(2,8)]]
    };

    private const int Samples = 4;

    // The output is top-down BGRA, with straight alpha for both WPF and RT_ICON.
    internal static byte[] Render(string style, string glyph, bool running, int size, bool light)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, 96);
        var side = size * Samples;
        var scale = side / 16d;
        var canvas = new int[side * side];
        bool ring = style == "ring", plain = style == "digits", off = glyph == "X", warn = glyph == "!";
        int accent = warn ? 0xffb441 : off ? 0xff6575 : running ? 0x44e4c1 : 0x46adff;
        int ink = plain ? light ? warn ? 0xad5200 : off ? 0xcc2035 : running ? 0x00735f : 0x0064c8
                                  : running ? 0x4ce3bd : off || warn ? accent : 0x60b5ff
                        : off || warn ? accent : 0xffffff;
        if (!plain)
        {
            for (int y = 0; y < side; y++)
            {
                var fill = off || warn ? 0x133564 : running
                    ? Mix(0x11aa90, 0x036651, y / (double)side) : Mix(0x1396f4, 0x1258d5, y / (double)side);
                for (int x = 0; x < side; x++)
                {
                    double dx = (x + .5) / scale - 8, dy = (y + .5) / scale - 8;
                    if (ring)
                    {
                        var radius = dx * dx + dy * dy;
                        if (radius <= 64) canvas[y * side + x] = radius < 39 ? 0x101c30 :
                            dy < 0 && Math.Abs(dx) < 2.2 && !off ? 0x384860 : accent;
                    }
                    else
                    {
                        var ax = Math.Max(0, Math.Abs(dx) - 4.6);
                        var ay = Math.Max(0, Math.Abs(dy) - 4.6);
                        if (ax * ax + ay * ay <= 3.4 * 3.4) canvas[y * side + x] = fill;
                    }
                }
            }
        }

        // Rasterize only the bounding box of a stroke. Round caps keep the
        // tiny digits readable without a per-size font dependency.
        void Line(double x1, double y1, double x2, double y2, double width)
        {
            double r = width / 2, dx = x2 - x1, dy = y2 - y1, len2 = dx * dx + dy * dy;
            int left = Math.Max(0, (int)((Math.Min(x1, x2) - r) * scale));
            int top = Math.Max(0, (int)((Math.Min(y1, y2) - r) * scale));
            double right = Math.Min(side, (Math.Max(x1, x2) + r) * scale);
            double bottom = Math.Min(side, (Math.Max(y1, y2) + r) * scale);
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                double u = (x + .5) / scale - x1, v = (y + .5) / scale - y1;
                double t = len2 == 0 ? 0 : Math.Clamp((u * dx + v * dy) / len2, 0, 1);
                u -= t * dx;
                v -= t * dy;
                if (u * u + v * v <= r * r) canvas[y * side + x] = ink;
            }
        }

        if (off)
        {
            var pad = plain ? 3 : ring ? 4.8 : 4.3;
            Line(pad, pad, 16 - pad, 16 - pad, plain ? 2.7 : 2.15);
            Line(pad, 16 - pad, 16 - pad, pad, plain ? 2.7 : 2.15);
        }
        else if (glyph == "clock")
        {
            double radius = plain ? 6.5 : ring ? 4.35 : 5;
            for (int n = 0; n < 32; n++)
            {
                double a = n * Math.PI / 16, b = (n + 1) * Math.PI / 16;
                Line(8 + radius * Math.Cos(a), 8 + radius * Math.Sin(a),
                    8 + radius * Math.Cos(b), 8 + radius * Math.Sin(b), 1.4);
            }
            Line(8, 5.65, 8, 8, 1.45);
            Line(8, 8, 9.8, 9.2, 1.45);
        }
        else
        {
            var (width, height, pen) = (ring, plain, glyph.Length) switch
            {
                (true, _, 1) => (4.3, 7.1, 1.85),
                (true, _, 2) => (8.4, 5.85, 1.4),
                (true, _, _) => (9.55, 4.95, 1.08),
                (_, true, 1) => (5.6, 9.4, 2.4),
                (_, true, 2) => (12.6, 9.4, 2.1),
                (_, true, _) => (14.0, 9.0, 1.55),
                (_, _, 1) => (5.25, 8.25, 2.1),
                (_, _, 2) => (11.0, 8.0, 1.8),
                _ => (12.6, 7.3, 1.35)
            };
            var sx = width / (4 + 7 * (glyph.Length - 1));
            var left = 8 - width / 2;
            var top = (plain ? 6.5 : 8) - height / 2;
            foreach (var c in glyph)
            {
                foreach (var path in Strokes[c])
                    for (int i = 1; i < path.Length; i++)
                        Line(left + path[i-1].X * sx, top + path[i-1].Y * height / 8,
                            left + path[i].X * sx, top + path[i].Y * height / 8, pen);
                left += 7 * sx;
            }
            if (plain && running)
            {
                for (var i = 2; i <= 12; i += 5) Line(i, 15, i + 2, 15, 1.8);
            }
            else if (plain) Line(2, 15, 14, 15, 1.8);
        }
        return Downsample(canvas, size);
    }

    private static int Mix(int a, int b, double t)
    {
        int Channel(int shift) => (int)(((a >> shift) & 255) * (1-t) + ((b >> shift) & 255) * t);
        return Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    private static byte[] Downsample(int[] canvas, int size)
    {
        var output = new byte[size * size * 4];
        int offset = 0;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++, offset += 4)
        {
            int r = 0, g = 0, b = 0, coverage = 0;
            for (int j = 0; j < Samples; j++)
            for (int i = 0; i < Samples; i++)
            {
                int color = canvas[(y * Samples + j) * size * Samples + x * Samples + i];
                if (color == 0) continue;
                coverage++;
                r += color >> 16;
                g += (color >> 8) & 255;
                b += color & 255;
            }
            if (coverage == 0) continue;
            output[offset] = (byte)(b / coverage);
            output[offset + 1] = (byte)(g / coverage);
            output[offset + 2] = (byte)(r / coverage);
            output[offset + 3] = (byte)(255 * coverage / (Samples * Samples));
        }
        return output;
    }
}
