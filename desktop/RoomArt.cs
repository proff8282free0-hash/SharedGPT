using System.Windows;
using System.Windows.Media;

namespace SharedChat;

// Original vector scenes. The chat and the picker use the same frozen drawing.
internal static class RoomArt
{
    internal static readonly string[] Keys =
        ["ocean", "forest", "sunset", "lavender", "aurora", "space", "garden", "travel"];

    internal static string Label(string key) => key switch
    {
        "ocean" => L.Pick("Океан", "Ocean"),
        "forest" => L.Pick("Лес", "Forest"),
        "sunset" => L.Pick("Закат", "Sunset"),
        "lavender" => L.Pick("Сирень", "Lavender"),
        "aurora" => L.Pick("Сияние", "Aurora"),
        "space" => L.Pick("Космос", "Space"),
        "garden" => L.Pick("Сад", "Garden"),
        "travel" => L.Pick("В пути", "On the road"),
        _ => L.Pick("Обычный", "Default")
    };

    private static readonly Dictionary<(string, bool), Brush> Cache = [];
    private static readonly Rect Frame = new(0, 0, 1000, 640);

    internal static Brush Create(string key, bool dark)
    {
        if (!Keys.Contains(key)) return Brushes.Transparent;
        lock (Cache)
        {
            if (Cache.TryGetValue((key, dark), out var cached)) return cached;
            var group = new DrawingGroup { ClipGeometry = new RectangleGeometry(Frame) };
            using (var dc = group.Open()) new Scene(dc, dark).Paint(key);
            var brush = new DrawingBrush(group)
            {
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = Frame,
                Stretch = Stretch.UniformToFill
            };
            brush.Freeze();
            return Cache[(key, dark)] = brush;
        }
    }

    private sealed class Scene(DrawingContext dc, bool dark)
    {
        private Color Tint(uint day, uint night)
        {
            var rgb = dark ? night : day;
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        private SolidColorBrush Ink(uint day, uint night) => new(Tint(day, night));
        private LinearGradientBrush Fade(uint top, uint bottom, uint nightTop, uint nightBottom) =>
            new(Tint(top, nightTop), Tint(bottom, nightBottom), 90);

        private void Fill(Brush brush) => dc.DrawRectangle(brush, null, Frame);
        private void Shape(Brush brush, string path) => dc.DrawGeometry(brush, null, Geometry.Parse(path));
        private void Dot(Brush brush, double x, double y, double radius) =>
            dc.DrawEllipse(brush, null, new Point(x, y), radius, radius);

        private void Place(double x, double y, double scale = 1, double angle = 0)
        {
            Matrix matrix = Matrix.Identity;
            matrix.Scale(scale, scale);
            matrix.Rotate(angle);
            matrix.Translate(x, y);
            dc.PushTransform(new MatrixTransform(matrix));
        }

        internal void Paint(string key)
        {
            switch (key)
            {
                case "ocean": Ocean(); break;
                case "forest": Forest(); break;
                case "sunset": Sunset(); break;
                case "lavender": Lavender(); break;
                case "aurora": Aurora(); break;
                case "space":
                    Pattern(Fade(0xE2E5FF, 0xD6EBFF, 0x222141, 0x112C40), Ink(0xA1A7DD, 0x424875), Space);
                    break;
                case "garden":
                    Pattern(Fade(0xECF6DA, 0xCDF0EB, 0x20352E, 0x142C35), Ink(0x91C4AA, 0x41695C), Garden);
                    break;
                case "travel":
                    Pattern(Fade(0xFFF1CF, 0xFFDEDB, 0x392D2A, 0x351E2F), Ink(0xDCAB8A, 0x6B4C4D), Travel);
                    break;
            }
            // Quiet the backdrop behind dates, hints and the composer.
            var wash = Ink(0xFCFCFF, 0x111524);
            wash.Opacity = dark ? 0.30 : 0.34;
            Fill(wash);
        }

        private void Birds(double x, double y, Brush brush)
        {
            Place(x, y);
            Shape(brush, "M0 0 Q16 -5 25 6 Q32 -8 51 -9 Q35 -5 26 13 Q15 2 0 0Z " +
                "M56 19 Q68 16 75 24 Q80 13 95 14 Q83 16 76 29 Q66 20 56 19Z " +
                "M41 44 Q50 42 55 47 Q60 40 70 41 Q60 44 55 51 Q50 46 41 44Z");
            dc.Pop();
        }

        private void Reflections(Brush brush, double center, double horizon)
        {
            var rng = new Random(11);
            dc.PushOpacity(0.55);
            for (int i = 0; i < 65; i++)
            {
                double depth = rng.NextDouble();
                double x = center + (rng.NextDouble() - .5) * (135 + depth * 160);
                var at = new Point(x, horizon + depth * 185);
                dc.DrawEllipse(brush, null, at, rng.Next(4, 36), 1.4 + depth);
            }
            dc.Pop();
        }

        private void Ocean()
        {
            Fill(Fade(0xB0DDFB, 0xFFFFEF, 0x0C213D, 0x34758A));
            Brush sky = Ink(0xF5FFFF, 0x3A627A);
            Shape(sky, "M-10 176 Q36 155 79 168 C85 109 175 96 201 156 Q253 135 283 177 L338 184 H-10Z " +
                "M669 208 Q707 196 735 201 Q754 165 797 178 C826 118 899 145 909 185 Q962 178 1010 207Z");
            Birds(523, 162, Ink(0x6298BE, 0x769BB6));
            Shape(Ink(0xA2D8E0, 0x234256), "M493 334 Q568 322 638 281 T779 272 Q820 292 875 257 L1000 216 V349 H493Z");
            Shape(Ink(0x7FC3D0, 0x163446), "M680 340 Q784 331 842 299 T1000 271 V362 H680Z M0 282 L92 310 L170 339 H0Z");
            dc.DrawRectangle(Fade(0xC5F5F1, 0x74C9DD, 0x266174, 0x123757), null, new Rect(0, 333, 1000, 307));
            Reflections(sky, 662, 336);
            // Two sails, a pennant, the hull and its broken reflection.
            Shape(Ink(0x5D96B3, 0x729BB3), "M303 213 H306 V363 H303Z M225 359 L379 355 L354 376 H247Z " +
                "M246 382 H356 L328 386 H262Z M278 392 H318 L312 395 H275Z");
            Shape(Ink(0xFFFFFF, 0x7AA9BC), "M298 222 L298 349 L232 353 Q287 295 298 222Z");
            Shape(Ink(0xF7FEFE, 0x56839F), "M312 239 Q358 284 369 347 L312 349Z");
            Shape(Ink(0xED9787, 0xC9888C), "M303 211 V228 L263 216Z");
            Shape(Ink(0x90DAD9, 0x154862), "M0 442 Q156 409 334 450 T704 430 Q859 393 1000 426 V640 H0Z");
            Shape(Ink(0x71C4DD, 0x193853), "M0 457 Q161 502 343 470 T742 477 Q877 492 1000 459 V640 H0Z");
            Shape(sky, "M0 415 Q110 376 217 405 Q108 389 0 423Z M414 435 Q530 395 625 415 Q532 404 414 435Z " +
                "M750 450 Q864 414 967 446 Q858 426 750 450Z");
        }

        private void Forest()
        {
            Fill(Fade(0xC7E9E8, 0xFFF6D8, 0x102D3B, 0x426556));
            Dot(Ink(0xFFFCE6, 0x698D7D), 721, 219, 65);
            Shape(Ink(0xA2CDC4, 0x2A504E), "M0 277 L100 208 L156 226 L313 110 L425 237 L490 209 " +
                "L635 326 L752 259 L794 277 L926 168 L1000 223 V433 H0Z");
            Shape(Ink(0x86BAB4, 0x204549), "M313 110 L275 209 L299 203 L229 299 L180 273 L107 307Z " +
                "M926 168 L888 251 L907 232 L833 312 L774 294Z");
            Shape(Ink(0xF3FEF6, 0x537B78), "M196 197 L313 110 L399 207 L316 161 L324 186 L292 161 L249 197 L264 173Z " +
                "M848 233 L926 168 L1000 223 L934 197 L904 226 L903 210Z");
            Birds(566, 161, Ink(0x78ABA2, 0x598A8A));
            Shape(Ink(0xAAD8BE, 0x355E54), "M0 243 Q151 238 349 318 T786 307 Q898 269 1000 274 V640 H0Z");
            var pine = Geometry.Parse("M0 0 L12 30 L7 28 L18 51 L10 48 L24 74 L14 70 L29 96 L3 92 V108 H-3 V92 " +
                "L-29 96 L-14 70 L-24 74 L-10 48 L-18 51 L-7 28 L-12 30Z");
            var rng = new Random(47);
            void Ridge(Brush brush, int height, int wave, int spacing)
            {
                var ridge = new StreamGeometry();
                using (var line = ridge.Open())
                {
                    line.BeginFigure(new Point(-40, 640), true, true);
                    for (int x = -40; x <= 1070; x += spacing)
                    {
                        double y = height + wave * Math.Sin((x - 130) / 207.0);
                        line.LineTo(new Point(x, y), true, false);
                        double size = (.56 + .75 * rng.NextDouble()) * spacing / 31;
                        Place(x, y - 86 * size, size);
                        dc.DrawGeometry(brush, null, pine);
                        dc.Pop();
                    }
                    line.LineTo(new Point(1070, 640), true, false);
                }
                dc.DrawGeometry(brush, null, ridge);
            }
            Ridge(Ink(0x8EC9B8, 0x234C48), 378, -37, 13);
            Ridge(Ink(0x72B6A9, 0x193D39), 422, 69, 25);
            Ridge(Ink(0x569F95, 0x0D292D), 508, 90, 50);
        }

        private void Sunset()
        {
            Fill(Fade(0xF6B1B6, 0xFFF0BC, 0x39223B, 0xA14E41));
            Brush sun = Ink(0xFFFAD1, 0xD88E61);
            Dot(sun, 361, 289, 106);
            Shape(Ink(0xFFC9AE, 0x7A3F4A), "M0 213 H222 L318 218 L237 224 H0Z M406 239 L645 227 L746 239Z " +
                "M0 270 H248 L383 276 H0Z M321 313 L522 302 H1000 V313Z");
            Birds(557, 188, Ink(0xC87379, 0xB77079));
            Shape(Ink(0xE6948C, 0x51273C), "M0 276 Q125 261 277 355 H0Z M537 351 C713 332 801 238 1000 270 V355Z");
            dc.DrawRectangle(Fade(0xFEC7A2, 0xDB8A9A, 0x773950, 0x371C39), null, new Rect(0, 345, 1000, 295));
            Reflections(sun, 361, 348);
            Brush land = Ink(0xBE7380, 0x2F1D32);
            Shape(land, "M1000 354 Q929 369 845 426 T588 525 Q870 538 1000 474Z");
            foreach (var (x, y, size) in new[] { (751, 201, 1.0), (888, 239, .68) })
            {
                Place(x, y, size);
                Shape(land, "M-5 0 Q77 100 51 254 H71 Q88 97 5 0Z");
                foreach (int angle in new[] { -127, -83, -44, -3, 35, 83, 129 })
                {
                    dc.PushTransform(new RotateTransform(angle));
                    Shape(land, "M0 0 Q52 -65 119 11 Q93 -1 76 -3 L70 -14 L70 -3 L50 -5 L42 -16 L44 -5 Q15 -1 0 6Z");
                    dc.Pop();
                }
                dc.Pop();
            }
        }

        private void Lavender()
        {
            Fill(Fade(0xD6CAFA, 0xFFE9ED, 0x271A44, 0x6F406A));
            Dot(Ink(0xFFF7FB, 0x956A9E), 701, 213, 59);
            Shape(Ink(0xD2BBE9, 0x553868), "M0 246 Q195 214 450 303 C607 378 792 220 1000 263 V640 H0Z");
            Shape(Ink(0xC0ADE8, 0x492F59), "M0 307 C364 423 620 284 1000 326 V640 H0Z");
            Shape(Ink(0xB89AD8, 0x322449), "M0 447 Q226 281 529 396 T1000 379 V640 H0Z");
            Brush stem = Ink(0x8074AC, 0x352C57);
            Brush leaf = Ink(0x999ECF, 0x4D547F);
            Brush[] colors = [Ink(0xBA87D3, 0x65488D), Ink(0xDAC1F8, 0x86609C),
                Ink(0x9B7EC4, 0x4D3278), Ink(0xF5D6F4, 0xA97EB5)];
            Brush heart = Ink(0xFFF7D8, 0xE2B8B8);
            var petal = Geometry.Parse("M0 -4 C-18 -26 18 -26 0 -4 C26 -18 26 18 2 0 C18 26 -18 26 -2 0 C-26 18 -26 -18 0 -4Z");
            var rng = new Random(9);
            // Stems and sprays grow into the frame from opposite corners.
            foreach (var (x, y, size, angle) in new[] { (-49, 111, 1.0, 7), (1040, 526, 1.1, 202) })
            {
                Place(x, y, size, angle);
                Shape(stem, "M0 10 Q150 11 301 104 Q172 39 0 29Z M126 41 Q199 111 221 198 Q193 121 110 39Z");
                Shape(leaf, "M85 35 Q126 -18 185 19 Q147 20 85 35Z M132 65 Q53 64 87 154 Q135 122 132 65Z " +
                    "M178 108 Q171 180 147 200 Q112 147 178 108Z M202 63 Q240 -3 312 70 Q250 86 202 63Z");
                foreach (var (cx, cy, tilt) in new[] { (257, 88, 10), (193, 148, 48) })
                {
                    Place(cx, cy, 1, tilt);
                    for (int i = 0; i < 36; i++)
                    {
                        double t = i / 36.0;
                        double radius = 52 * (1 - t);
                        Place(145 * t, (2 * rng.NextDouble() - 1) * radius, 1.25 - .6 * t, rng.Next(90));
                        dc.DrawGeometry(colors[rng.Next(colors.Length)], null, petal);
                        Dot(heart, 0, -1, 3.4);
                        dc.Pop();
                    }
                    dc.Pop();
                }
                dc.Pop();
            }
        }

        private void Aurora()
        {
            Fill(Fade(0xA3B4EB, 0xD8FFFF, 0x111435, 0x254872));
            Brush star = Ink(0xFAFEFF, 0xADC7EC);
            var rng = new Random(23);
            for (int i = 0; i < 140; i++) Dot(star, rng.Next(1000), rng.Next(327), .5 + rng.NextDouble() * 1.6);
            var lights = Fade(0xB7C7F9, 0x85F5DC, 0x1C2047, 0x24B89D);
            var start = lights.GradientStops[0].Color;
            lights.GradientStops[0].Color = Color.FromArgb(0, start.R, start.G, start.B);
            Shape(lights, "M0 0 H1000 V142 C745 347 743 27 507 216 C242 430 214 173 0 288Z");
            Shape(lights, "M0 0 H1000 V108 Q841 196 778 142 Q640 17 458 162 T0 191Z");
            dc.PushOpacity(.15);
            for (int x = 0; x < 1000; x += 7)
            {
                double height = 190 + 50 * Math.Sin((x - 154) / 118.0) + rng.Next(38);
                dc.DrawRectangle(lights, null, new Rect(x, 0, rng.Next(1, 6), height));
            }
            dc.Pop();
            Shape(star, "M278 135 C247 185 285 233 341 218 C274 280 201 178 278 135Z");
            Shape(Ink(0x94B2D7, 0x283761), "M0 193 L182 310 L253 269 L336 317 L485 226 L615 332 " +
                "L742 210 L811 255 L870 226 L1000 322 V640 H0Z");
            Shape(Ink(0xEFFCFF, 0x57759A), "M404 276 L485 226 L564 290 L485 251 L466 277 L457 258Z " +
                "M669 280 L742 210 L811 255 L756 238 L771 261 L731 242Z");
            Shape(Ink(0x7394C9, 0x132344), "M0 241 L250 376 L372 329 L583 414 L762 319 L840 347 L1000 261 V640 H0Z");
            Shape(Fade(0xBBD8F8, 0x9EA6DD, 0x305171, 0x212B54), "M0 396 H1000 V640 H0Z");
            Reflections(star, 296, 399);
            Shape(Ink(0x5D7FB5, 0x111C39), "M0 334 L161 417 L323 438 L0 465Z M1000 364 L839 424 L693 453 L1000 469Z");
        }

        // A tile contains two staggered rows. Tile inside the fixed composition so
        // the picker shows the whole repeat even on a thumbnail smaller than it.
        private void Pattern(Brush background, Brush ink, string[] motifs)
        {
            Fill(background);
            var tile = new DrawingGroup();
            var pen = new Pen(ink, 1.9)
            {
                LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
            };
            using (var d = tile.Open())
            {
                for (int i = 0; i < motifs.Length; i++)
                {
                    double x = 36 + (i % 4) * 92 + (i / 4) * 22;
                    double y = 44 + (i / 4) * 86;
                    d.PushTransform(new TranslateTransform(x - 24, y - 24));
                    d.PushTransform(new RotateTransform((i * 13) % 40 - 21, 24, 24));
                    d.DrawGeometry(null, pen, Geometry.Parse(motifs[i]));
                    d.Pop();
                    d.Pop();
                    d.DrawEllipse(ink, null, new Point(x - 31, y - 26), 2.4, 2.4);
                    d.DrawEllipse(ink, null, new Point(x + 24, y + 31), 1.8, 1.8);
                    d.PushTransform(new TranslateTransform(x - 24, y + 34));
                    d.DrawGeometry(ink, null, Geometry.Parse("M0 -7 Q0 0 7 0 Q0 0 0 7 Q0 0 -7 0 Q0 0 0 -7Z"));
                    d.Pop();
                }
            }
            var bounds = new Rect(0, 0, 368, 172);
            Fill(new DrawingBrush(tile)
            {
                TileMode = TileMode.Tile, Viewport = bounds, Viewbox = bounds,
                ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute
            });
        }

        private static readonly string[] Space =
        [
            // Rocket, moon, sun, telescope.
            "M13 24 Q21 6 43 5 Q42 27 24 35Z M15 20 L6 24 L4 35 L14 30 M28 33 L24 42 L13 44 L18 35 M12 34 L5 42 M30 12 A4 4 0 1 0 31 20 A4 4 0 1 0 30 12Z",
            "M22 4 A20 20 0 1 0 44 29 Q16 35 22 4Z M34 6 L36 14 L42 16 L36 18 L34 24 L32 18 L26 16 L32 14Z",
            "M24 13 A11 11 0 1 0 24 35 A11 11 0 1 0 24 13Z M24 3V9 M24 39V45 M3 24H9 M39 24H45 M9 9L13 13 M35 35L39 39 M9 39L13 35 M35 13L39 9",
            "M10 19 L36 4 L44 18 L17 31Z M11 22 L4 26 L7 32 L15 28 M32 7L39 20 M25 27V44 M25 27L14 44 M25 27L36 44",
            // Saturn, constellation, comet, UFO.
            "M24 8 A16 16 0 1 0 24 40 A16 16 0 1 0 24 8Z M9 23 C-16 41 29 38 45 18 Q48 12 38 14 M9 28 Q24 27 39 17",
            "M6 38 L15 20 L26 31 L40 9 L19 7 M4 38H8 M6 36V40 M12 20H18 M15 17V23 M24 31H28 M26 29V33 M38 9H42 M40 7V11 M17 7H21",
            "M18 20 A12 12 0 1 0 28 36 L44 6Z M13 16L29 5 M32 34L45 20 M17 27Q10 30 15 36",
            "M4 23 Q24 11 44 23 Q44 34 24 34 Q4 34 4 23Z M12 19 Q24 -5 36 19 M6 23 Q24 30 42 23 M18 38L14 44 M24 38V45 M30 38L34 44"
        ];

        private static readonly string[] Garden =
        [
            // Flower, butterfly, cherries, sprig.
            "M24 13 C34 -5 47 10 35 20 C54 24 41 43 30 34 C29 49 12 45 16 32 C-4 40 1 15 13 20 C3 5 23 0 24 13Z M24 18 A6 6 0 1 0 24 30 A6 6 0 1 0 24 18Z",
            "M24 23 C46 -9 51 24 36 26 C49 37 29 48 24 30 C19 48 -1 37 12 26 C-3 24 2 -9 24 23Z M24 30 V20 L18 12 M24 20 L30 12",
            "M12 24 A9 9 0 1 0 12 42 A9 9 0 1 0 12 24Z M34 22 A9 9 0 1 0 34 40 A9 9 0 1 0 34 22Z M12 26 Q21 20 23 5 Q33 12 34 25 M23 5 Q38 1 42 14 Q27 15 23 5Z",
            "M5 43 L35 13 M24 24 Q22 7 41 6 Q41 24 24 24Z M17 31 Q5 29 9 14 Q20 16 17 31Z M17 31 Q26 25 37 36 Q21 43 17 31Z",
            // Watering can, mushroom, tulip, leaf.
            "M15 17 H37 V39 H15Z M15 25 L4 16 L3 21 L15 34 M37 19 C48 15 48 35 37 32 M18 16 Q26 -4 34 16 M23 24H29 M26 21V27",
            "M4 25 C7 -2 41 -2 44 25Z M19 25 Q8 45 24 44 Q40 45 29 25 M15 19L16 18 M25 12L26 13 M32 19L33 18",
            "M24 25 Q10 25 12 5 L20 11 L24 4 L28 11 L36 5 Q38 25 24 25Z M24 25V44 Q7 40 5 27 Q20 29 24 44 Q42 39 43 27 Q28 28 24 44",
            "M11 37 Q2 14 42 6 Q42 45 11 37Z M4 44 L34 14 M19 29 L19 20 M25 23 H34"
        ];

        private static readonly string[] Travel =
        [
            // Paper plane, camera, mountain pass, backpack.
            "M3 19 L44 5 L31 43 L20 31 L13 39 L14 25Z M14 25 L44 5 L20 31",
            "M4 15 H14 L17 9 H31 L34 15 H44 V39 H4Z M24 19 A8 8 0 1 0 24 35 A8 8 0 1 0 24 19Z M36 20H39",
            "M3 40 L20 8 L36 40Z M27 21 L32 13 L45 40 H36 M14 20 L19 17 L24 22 L25 18 M35 6 H41",
            "M9 43 V25 C9 3 39 3 39 25 V43Z M19 9 Q24 -2 29 9 M15 43 V27 H33 V43 M15 32 H33 M22 18 H26",
            // Compass, road van, hot air balloon, folded map.
            "M24 6 A18 18 0 1 0 24 42 A18 18 0 1 0 24 6Z M14 34 L20 20 L34 14 L28 28Z M20 20 L28 28",
            "M8 37 H4 V12 H33 L44 27 V37 H40 M16 37 H32 M18 12 V26 H5 M25 12 V26 H43 M8 37 A4 4 0 1 0 16 37 A4 4 0 1 0 8 37Z M32 37 A4 4 0 1 0 40 37 A4 4 0 1 0 32 37Z",
            "M19 33 C-15 -4 63 -4 29 33Z M24 5 Q11 17 23 33 M24 5 Q37 17 25 33 M20 37 H28 V43 H20Z",
            "M4 12 L17 6 L31 12 L44 6 V36 L31 42 L17 36 L4 42Z M17 6 V36 M31 12 V42 M8 26 L12 22 M20 21 L27 28 M36 22 L40 26 M36 26 L40 22"
        ];
    }
}
