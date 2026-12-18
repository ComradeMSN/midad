using System.IO.Compression;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Midad.Engine;
using Midad.Models;
using Midad.ViewModels;
using SkiaSharp;

// Headless checks (no window needed): dotnet run -c Release
AppBuilder.Configure<Midad.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).UseSkia().SetupWithoutStarting();
var fails = FlagTests.Engine() + FlagTests.Tool() + LabelTests.Engine() + LabelTests.Tool() + NationTests.Engine() + NationTests.Tool()
    + BatchTests.Engine() + BatchTests.Tool() + UpdateTests.Tool() + AnnexTests.Engine() + AnnexTests.Tool() + AnnexTests.Whole()
    + StateLabelTests.Engine() + StateLabelTests.Tool() + StateLabelTests.Queue() + StateLabelTests.Water();
Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails;

/// <summary>Placed flags (Phase 3): picture scaling, tiles, undo, .midad round trip, and the Flag tool itself.</summary>
static class FlagTests
{
    private static int fails;
    private static SKColor PxOf(TileBuffer b, int x, int y) => PaintEngine.Sample(b, x, y);
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    public static int Engine()
    {
        fails = 0;
        byte[] MakePng(int w, int h)
        {
            using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.White);
                using var red = new SKPaint { Color = SKColors.Red };
                c.DrawRect(0, 0, w, h / 3f, red);           // top third red
                using var green = new SKPaint { Color = new SKColor(0, 128, 0) };
                c.DrawRect(0, 2 * h / 3f, w, h / 3f + 1, green); // bottom third green
            }
            using var img = SKImage.FromBitmap(bmp);
            return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        }

        var png = MakePng(960, 480);
        var pic = new FlagPicture(png);
        Check(pic.Width == 960 && pic.Height == 480 && Math.Abs(pic.Aspect - 2) < 1e-9, "picture size read from PNG");
        var small = pic.Scaled(60, 30);
        Check(small.Width == 60 && small.Height == 30, "scaled to 60 x 30");
        var top = small.GetPixel(30, 3); var mid = small.GetPixel(30, 15); var bot = small.GetPixel(30, 27);
        Check(top.Red > 240 && top.Green < 15, $"scaled top stays red {top}");
        Check(mid.Red > 240 && mid.Green > 240 && mid.Blue > 240, $"scaled middle stays white {mid}");
        Check(bot.Green > 110 && bot.Red < 15, $"scaled bottom stays green {bot}");
        Check(small.GetPixel(0, 0).Alpha == 255 && small.GetPixel(59, 29).Alpha == 255, "edges fully opaque (no soft border / shadow)");
        Check(ReferenceEquals(pic.Scaled(60, 30), small), "scaled size is cached");
        var big = pic.Scaled(1920, 960);
        Check(big.GetPixel(5, 5).Red > 240 && big.GetPixel(5, 5).Green < 15, "enlarging works");

        // Around / Resized / FromCorner
        var r = PlacedFlag.Around(pic, 530, 515, 30);
        Check(r.Width == 60 && r.Height == 30 && r.Left == 500 && r.Top == 500, $"Around centres the flag {r}");
        var f = new PlacedFlag(pic) { Rect = r };
        var rr = f.Resized(60);
        Check(rr.Width == 120 && rr.Height == 60 && rr.Left == 470 && rr.Top == 485, $"Resized keeps the centre {rr}");
        var fc = PlacedFlag.FromCorner(pic, r, 2, 620, 520); // drag bottom-right to the right: anchor top-left 500,500
        Check(fc.Left == 500 && fc.Top == 500 && fc.Width == 120 && fc.Height == 60, $"corner resize keeps shape and anchor {fc}");
        var fc0 = PlacedFlag.FromCorner(pic, r, 0, 540, 520); // drag top-left inwards: anchor bottom-right 560,530
        Check(fc0.Right == 560 && fc0.Bottom == 530 && fc0.Height == 10 && fc0.Width == 20, $"top-left corner resize anchors bottom-right {fc0}");
        var tiny = PlacedFlag.FromCorner(pic, r, 2, 500, 500);
        Check(tiny.Height == 4, "never smaller than 4 px");

        // Render across 4 tiles, then move away (no frame, no name: the picture only)
        var plain = new FlagLook(Frame: 0, Names: false);
        var buf = new TileBuffer(4000, 2000);
        FlagRender.Render(buf, f, plain);
        var keys = buf.Keys().OrderBy(k => k).ToList();
        Check(keys.SequenceEqual(new[] { (0, 0), (0, 1), (1, 0), (1, 1) }), $"flag at 500,500 covers 4 tiles: {string.Join(" ", keys)}");
        SKColor Px(TileBuffer b, int x, int y)
        {
            var t = b.GetTile(x / 512, y / 512, false);
            return t == null ? SKColors.Transparent : t.GetPixel(x % 512, y % 512);
        }
        Check(Px(buf, 501, 501).Red > 240 && Px(buf, 501, 501).Alpha == 255, "pixel in tile 0,0 is red");
        Check(Px(buf, 530, 528).Green > 110, "pixel in tile 1,1 is green");
        Check(Px(buf, 499, 501).Alpha == 0 && Px(buf, 560, 501).Alpha == 0, "nothing outside the flag box");
        var before = f.Rect;
        f.Rect = SKRectI.Create(1600, 10, 60, 30);
        FlagRender.Render(buf, f, plain);
        Check(buf.Keys().SequenceEqual(new[] { (3, 0) }), $"moved flag: old tiles freed, one tile now: {string.Join(" ", buf.Keys())}");
        // partly off the map
        f.Rect = SKRectI.Create(3980, 1990, 60, 30);
        FlagRender.Render(buf, f, plain);
        Check(buf.Keys().SequenceEqual(new[] { (7, 3) }) && Px(buf, 3999, 1999).Alpha == 255, "flag partly off the map is clipped");
        f.Rect = SKRectI.Create(5000, 5000, 60, 30);
        FlagRender.Render(buf, f, plain);
        Check(buf.Keys().Count == 0, "flag fully off the map leaves no tiles");

        // Undo / redo of a move
        f.Rect = before; FlagRender.Render(buf, f, plain);
        var after = SKRectI.Create(100, 100, 60, 30);
        f.Rect = after; FlagRender.Render(buf, f, plain);
        var changed = 0;
        var cmd = new FlagEditCommand("Move Flag", buf, f, before, after, () => plain, () => changed++);
        var hist = new UndoHistory();
        hist.Push(cmd);
        hist.Undo();
        Check(f.Rect == before && Px(buf, 501, 501).Red > 240 && Px(buf, 101, 101).Alpha == 0 && changed == 1, "undo puts the flag back");
        hist.Redo();
        Check(f.Rect == after && Px(buf, 101, 101).Red > 240 && Px(buf, 501, 501).Alpha == 0 && changed == 2, "redo moves it again");

        // .midad round trip
        var doc = new CanvasDocument(4000, 2000);
        var era = new LayerNode("1945", LayerRole.EraFolder, Avalonia.Media.Colors.Tan);
        var map = new LayerNode("Map", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        map.Pixels.DrawRegion(SKRectI.Create(0, 0, 1000, 1000), c => c.Clear(SKColors.Tan));
        PlacedFlag Flag(SKRectI at) => new(pic) { Rect = at, Source = "Egypt/Egypt_1922.png", NameEn = "Egypt", NameAr = "مصر", Year = 1922 };
        // per the user: one Flags layer per era holds all its flags
        var p1 = Flag(SKRectI.Create(200, 200, 60, 30));
        var p2 = Flag(SKRectI.Create(700, 600, 120, 60));
        var flagsLayer = new LayerNode("Flags", LayerRole.Flags, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer(), PlacedFlags = [p1, p2] };
        FlagRender.RenderAll(flagsLayer.Pixels, flagsLayer.PlacedFlags);
        Check(Px(flagsLayer.Pixels!, 201, 201).Red > 240 && Px(flagsLayer.Pixels!, 701, 601).Red > 240, "one layer draws all its flags");
        era.Children.Add(flagsLayer); era.Children.Add(map);
        era.IsActiveEra = true;
        doc.Eras.Add(era);
        doc.Settings.FlagHeight = 60;
        var order = doc.DrawOrder();
        Check(order[^1].Node.Role == LayerRole.Flags && order[0].Node == map, "flags draw above the map");
        var path = Path.Combine(Path.GetTempPath(), "flagtest.midad");
        DocumentIO.SaveMidad(doc, path);
        using (var zip = ZipFile.OpenRead(path))
            Check(zip.Entries.Count(e => e.FullName.StartsWith("flags/")) == 1, "a picture placed twice is stored once");
        var back = DocumentIO.LoadMidad(path);
        var bl = back.AllNodes().Where(n => n.PlacedFlags != null).ToList();
        Check(bl.Count == 1 && bl[0].PlacedFlags!.Count == 2, "the Flags layer comes back with both flags");
        var bf = bl[0].PlacedFlags!;
        Check(bf[0].Rect == p1.Rect && bf[1].Rect == p2.Rect, "flag boxes and order kept");
        Check(bf[0].Picture.Png.AsSpan().SequenceEqual(png) && ReferenceEquals(bf[0].Picture, bf[1].Picture), "picture kept, shared");
        Check(bf[0].NameAr == "مصر" && bf[0].Year == 1922 && bf[0].Source == "Egypt/Egypt_1922.png", "names, year and source kept");
        Check(bl[0].Role == LayerRole.Flags && bl[0].Parent?.Name == "1945", "flag layer stays in its era");
        Check(Px(bl[0].Pixels!, 701, 601).Red > 240, "flag pixels saved");
        Check(back.Settings.FlagHeight == 60, "flag height remembered in the map");
        // moving after load still works from the picture
        var old = FlagRender.Bounds(bf[1], FlagLook.Default);
        bf[1].Rect = SKRectI.Create(10, 10, 240, 120);
        FlagRender.RenderAll(bl[0].Pixels!, bf, FlagLook.Default, SKRectI.Union(old, FlagRender.Bounds(bf[1], FlagLook.Default)));
        Check(Px(bl[0].Pixels!, 12, 12).Red > 240 && Px(bl[0].Pixels!, 701, 601).Alpha == 0 && Px(bl[0].Pixels!, 201, 201).Red > 240,
            "a loaded flag can be moved; the other flag stays drawn");

        // older maps (one layer per flag) open with the era's flags in one layer
        var two = new CanvasDocument(1000, 1000);
        var era2 = new LayerNode("1939", LayerRole.EraFolder, Avalonia.Media.Colors.Tan);
        foreach (var (nm, pf) in new[] { ("Egypt flag", p1), ("Egypt flag b", Flag(SKRectI.Create(500, 500, 60, 30))) })
        {
            var ln = new LayerNode(nm, LayerRole.Flags, Avalonia.Media.Colors.Transparent, era2) { Pixels = two.NewBuffer(), PlacedFlags = [pf] };
            era2.Children.Add(ln);
        }
        two.Eras.Add(era2);
        var oldPath = Path.Combine(Path.GetTempPath(), "flagtest-old.midad");
        DocumentIO.SaveMidad(two, oldPath);
        using (var zip = ZipFile.Open(oldPath, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("manifest.json")!;
            string json;
            using (var sr = new StreamReader(entry.Open())) json = sr.ReadToEnd();
            var root = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            void Down(System.Text.Json.Nodes.JsonNode? n)
            {
                if (n is not System.Text.Json.Nodes.JsonObject o) return;
                if (o["flags"] is System.Text.Json.Nodes.JsonArray arr) { var one = arr[0]!.DeepClone(); o.Remove("flags"); o["flag"] = one; }
                if (o["children"] is System.Text.Json.Nodes.JsonArray ch) foreach (var c in ch) Down(c);
            }
            foreach (var e in root["eras"]!.AsArray()) Down(e);
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            w.Write(root.ToJsonString());
        }
        using (var olddoc = DocumentIO.LoadMidad(oldPath))
        {
            var layers = olddoc.AllNodes().Where(n => n.PlacedFlags != null).ToList();
            Check(layers.Count == 1 && layers[0].PlacedFlags!.Count == 2 && layers[0].Name == "Flags", $"old one-flag layers are joined into one Flags layer ({layers.Count})");
        }
        File.Delete(oldPath);

        // Clone Era copies flags as their own objects
        var copy = era.Clone(null);
        var cf = copy.Children.First(c => c.PlacedFlags != null).PlacedFlags![0];
        Check(cf != p1 && cf.Rect == p1.Rect && cf.Picture == p1.Picture, "Clone Era copies placed flags");
        cf.Rect = SKRectI.Create(0, 0, 60, 30);
        Check(p1.Rect == SKRectI.Create(200, 200, 60, 30), "moving the copy leaves the original");

        File.Delete(path);

        // Arabic is shaped as a joined word (HarfBuzz), not letter by letter
        var tfAr = TextShaper.Typeface("DejaVu Sans", bold: true, italic: false, arabic: true);
        var word = TextShaper.Shape("مصر", tfAr, 40);
        var alone = TextShaper.Shape("م", tfAr, 40);
        Check(word.Glyphs.Length == 3 && alone.Glyphs.Length == 1, "three Arabic letters give three glyphs");
        Check(!word.Glyphs.Contains(alone.Glyphs[0]), "the joined meem is not the stand-alone meem (letters connect)");
        Check(word.Positions[0].X < word.Positions[2].X && word.Width > 0, "glyphs come in screen order");
        // numbers inside Arabic keep their own order (small bidi): the digits of 1945 are drawn 1, 9, 4, 5 from the left
        var mixed = TextShaper.Shape("عام 1945", tfAr, 40);
        var digits = TextShaper.Shape("1945", tfAr, 40);
        var firstDigit = Array.IndexOf(mixed.Glyphs, digits.Glyphs[0]);
        Check(firstDigit >= 0 && mixed.Glyphs.Skip(firstDigit).Take(4).SequenceEqual(digits.Glyphs) && firstDigit < 2, "1945 inside Arabic reads 1945, on the left of the word");
        var latin = TextShaper.Shape("Egypt", TextShaper.Typeface("DejaVu Sans", true, false, false), 40, spacing: 5);
        var latin0 = TextShaper.Shape("Egypt", TextShaper.Typeface("DejaVu Sans", true, false, false), 40);
        Check(Math.Abs(latin.Width - latin0.Width - 20) < 0.01, "letter spacing adds space between letters only");

        // Frame and name (per the user): drawn with the flag, name above it in the chosen language
        var nf = new PlacedFlag(pic) { Rect = SKRectI.Create(1000, 400, 120, 60), NameEn = "Egypt", NameAr = "مصر" };
        var nb = new TileBuffer(4000, 2000);
        var look = new FlagLook(Frame: 3.4, Names: true, Font: "DejaVu Sans", FontAr: "DejaVu Sans");
        FlagRender.Render(nb, nf, look);
        Check(Px(nb, 998, 450).Alpha == 255 && Px(nb, 998, 450).Red == 0 && Px(nb, 1121, 401).Red == 0 && Px(nb, 1121, 401).Alpha == 255, "2 px black frame around the flag");
        Check(Px(nb, 1001, 401).Red > 240, "the picture is inside the frame");
        var nbox = FlagRender.Bounds(nf, look);
        Check(nbox.Top < 400 - 20 && nbox.Bottom == 462 && nbox.Left <= 998, $"name box above the flag: {nbox}");
        int Ink(TileBuffer b, SKRectI area) { var k = 0; for (var y = area.Top; y < area.Bottom; y++) for (var x = area.Left; x < area.Right; x++) if (Px(b, x, y).Alpha > 128) k++; return k; }
        var above = SKRectI.Create(980, nbox.Top, 160, 398 - nbox.Top);
        var inkEn = Ink(nb, above);
        Check(inkEn > 50, $"English name drawn above the flag ({inkEn} px of ink)");
        Check(Ink(nb, SKRectI.Create(980, 300, 160, nbox.Top - 300)) == 0, "nothing above the name");
        int white = 0, black = 0;
        for (var y = nbox.Top; y < 398; y++) for (var x = 980; x < 1140; x++) { var c = Px(nb, x, y); if (c.Alpha == 255 && c.Red > 240) white++; if (c.Alpha == 255 && c.Red < 15) black++; }
        Check(white > 30 && black > 30, $"name is white with a black outline ({white} white, {black} black)");
        Check(FlagLook.Default.FrameFor(120) == 6 && FlagLook.Default.FrameFor(10) == 1 && (FlagLook.Default with { Frame = 0 }).FrameFor(120) == 0, "default frame: 6 px on a 120 px flag, at least 1 px, 0 = none");
        var spec = new PlacedFlag(pic) { Rect = SKRectI.Create(1000, 1000, 180, 120), NameEn = "Egypt" };
        if (Environment.GetEnvironmentVariable("MIDAD_PREVIEW") is { } prev)
        {
            var pb = new TileBuffer(1536, 1536);
            var pb3 = new TileBuffer(1536, 1536);
            FlagRender.Render(pb, new PlacedFlag(pic) { Rect = SKRectI.Create(700, 300, 180, 120), NameEn = "Bosnia and Herzegovina" }, FlagLook.Default with { Font = "DejaVu Serif" });
            FlagRender.Render(pb3, new PlacedFlag(pic) { Rect = SKRectI.Create(200, 300, 180, 120), NameEn = "Egypt" }, FlagLook.Default with { Font = "DejaVu Serif" });
            var pb2 = new TileBuffer(1536, 1536);
            FlagRender.Render(pb2, new PlacedFlag(pic) { Rect = SKRectI.Create(200, 300, 180, 120), NameEn = "Egypt", NameAr = "مصر" }, FlagLook.Default with { Arabic = true, FontAr = "DejaVu Sans" });
            using var outBmp = new SKBitmap(1100, 760);
            using (var oc = new SKCanvas(outBmp))
            {
                oc.Clear(new SKColor(0xAB, 0xA1, 0x94));
                foreach (var b in new[] { pb, pb3, pb2 })
                    for (var ty = 0; ty < 1; ty++) for (var tx = 0; tx < 3; tx++)
                        if (b.GetImage(tx, ty) is { } im) oc.DrawImage(im, tx * 512, b == pb2 ? 240 : 0);
            }
            using var fs = File.Create(prev);
            outBmp.Encode(fs, SKEncodedImageFormat.Png, 100);
        }
        var sbox = FlagRender.Bounds(spec, FlagLook.Default with { Font = "DejaVu Sans" });
        Check(sbox.Top >= 1000 - 6 - 58 - 3 && sbox.Top <= 1000 - 6 - 40 && sbox.Left == 994 && sbox.Bottom == 1126, $"old flag maker layout: name in a 58 px band over a 6 px frame ({sbox})");
        FlagRender.Render(nb, nf, look with { Arabic = true });
        var inkAr = Ink(nb, above);
        Check(inkAr > 50 && inkAr != inkEn, $"Arabic name drawn instead ({inkAr} px)");
        FlagRender.Render(nb, nf, look with { Names = false });
        Check(Ink(nb, above) == 0, "names off: nothing above the flag");
        FlagRender.Render(nb, new PlacedFlag(pic) { Rect = nf.Rect, NameEn = "Egypt" }, look with { Arabic = true });
        Check(Ink(nb, above) > 50, "Arabic view falls back to the English name when there is no Arabic one");
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "vmtest-" + Guid.NewGuid().ToString("N")[..6]);
        var lib = Path.Combine(root, "flags", "Egypt");
        Directory.CreateDirectory(lib);
        using (var bmp = new SKBitmap(300, 200))
        {
            bmp.Erase(SKColors.Red);
            using var img = SKImage.FromBitmap(bmp);
            File.WriteAllBytes(Path.Combine(lib, "Egypt_1922.png"), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }
        AppSettings.Dir = root;
        var vm = new MainWindowViewModel();
        vm.SetLibraryFolder(Path.Combine(root, "flags"));
        Check(vm.ColorsExpanded, "colours open with the brush");
        vm.SelectToolByKey("G");
        Check(!vm.ColorsExpanded, "colours fold away with the Flag tool");
        vm.ShowFlags();
        Check(vm.FlagCards.Count == 1, $"library shows the flag ({vm.FlagCards.Count})");
        Check(vm.FlagHeight == 120, $"new flags are 120 px by default ({vm.FlagHeight})");
        vm.PointerDown(1000, 1000, false, KeyModifiers.None);
        Check(vm.Document.History.Last == null || vm.Document.History.Last.Name != "Place Flag", "no placement without a picked flag");
        vm.PickedFlag = vm.FlagCards[0];
        var steps0 = vm.Document.History.Done.Count;
        vm.FlagHeight = 100;
        vm.PointerDown(1000, 1000, false, KeyModifiers.None);
        vm.PointerDrag(1100, 1050);
        vm.PointerUp();
        var n = vm.CurrentFlag!;
        Check(vm.SelectedLayer == n.Node && n.Node.Role == LayerRole.Flags && n.Node.Name == "Flags_1945", $"placed flag is in the selected Flags layer, named after the era ({n.Node.Name})");
        Check(n.Node.Parent == vm.ActiveEra && vm.ActiveEra!.Children[0] == n.Node, "the Flags layer sits at the top of the active era");
        Check(n.Flag!.Rect == SKRectI.Create(1025, 1000, 150, 100), $"centred where clicked, then dragged, 3:2 kept: {n.Flag.Rect}");
        Check(vm.Document.History.Done.Count == steps0 + 1 && vm.Document.History.Last!.Name == "Place Flag", "placing (and dragging) is one undo step");
        Check(vm.Overlay?.Frame != null, "handles shown");
        vm.EnterPressed();
        Check(vm.Overlay?.Frame == null && vm.SelectedLayer == n.Node, "Enter lets go of the flag");
        vm.PointerDown(1030, 1010, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.Overlay?.Frame != null, "clicking it selects it again");
        vm.DeselectCommand.Execute(null);
        Check(vm.Overlay?.Frame == null, "Ctrl+D lets go of the flag");
        vm.PointerDown(1030, 1010, false, KeyModifiers.None); vm.PointerUp();
        // move it
        vm.PointerDown(1030, 1010, false, KeyModifiers.None);
        vm.PointerDrag(1230, 1110);
        vm.PointerUp();
        Check(n.Flag.Rect.Left == 1225 && n.Flag.Rect.Top == 1100 && vm.Document.History.Last!.Name == "Move Flag", "drag moves an existing flag (own step)");
        // resize by bottom-right corner
        vm.ViewScale = 1;
        vm.PointerDown(1375, 1200, false, KeyModifiers.None);
        vm.PointerDrag(1525, 1300);
        vm.PointerUp();
        Check(n.Flag.Rect == SKRectI.Create(1225, 1100, 300, 200) && vm.Document.History.Last!.Name == "Resize Flag", $"corner drag resizes: {n.Flag.Rect}");
        Check(vm.FlagHeight == 200, "height box follows the resized flag");
        // next flag follows that size
        vm.PointerDown(3000, 3000, false, KeyModifiers.None);
        vm.PointerUp();
        var n2 = vm.CurrentFlag!;
        Check(n2.Flag != n.Flag && n2.Flag!.Rect.Height == 200, "a new flag is as tall as the previous one");
        Check(n2.Node == n.Node && n.List.Count == 2 && vm.Document.History.Last!.Name == "Place Flag", "the second flag goes into the same Flags layer (one step)");
        vm.UndoCommand.Execute(null);
        Check(n.List.Count == 1 && PxOf(n.Pixels, 3000, 3000).Alpha == 0 && PxOf(n.Pixels, 1230, 1110).Alpha == 255, "undo takes only that flag off");
        vm.RedoCommand.Execute(null);
        Check(n.List.Count == 2 && PxOf(n.Pixels, 3000, 3000).Alpha == 255, "redo puts it back");
        vm.PointerDown(3000, 3000, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.CurrentFlag?.Flag == n2.Flag, "click selects the flag inside the layer");
        // height box resizes the selected flag
        vm.FlagHeight = 50;
        Check(n2.Flag!.Rect.Height == 50 && n2.Flag.Rect.Width == 75, "height box resizes the selected flag");
        // nudge twice = one step
        var c0 = vm.Document.History.Done.Count;
        vm.NudgeFlag(1, 0); vm.NudgeFlag(1, 0);
        Check(vm.Document.History.Done.Count == c0 + 1, "two quick nudges are one undo step");
        var r2 = n2.Flag.Rect;
        vm.UndoCommand.Execute(null);
        Check(n2.Flag.Rect.Left == r2.Left - 2, "undo takes back the nudges");
        // delete
        vm.DeletePressed();
        Check(!n2.List.Contains(n2.Flag) && n.List.Contains(n.Flag) && PxOf(n.Pixels, 3000, 3000).Alpha == 0 && PxOf(n.Pixels, 1230, 1110).Alpha == 255,
            "Delete removes the selected flag, the others stay");
        vm.UndoCommand.Execute(null);
        Check(n2.List.Contains(n2.Flag) && PxOf(n.Pixels, 3000, 3000).Alpha == 255, "undo brings it back");
        // brush refused on a flag layer
        vm.SelectedLayer = n2.Node;
        vm.SelectToolByKey("B");
        Check(vm.ColorsExpanded, "colours come back after the Flag tool");
        vm.PointerDown(3000, 3000, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.SelectedLayer != n2.Node ? vm.SelectedLayer?.PlacedFlags == null : vm.StatusMessage.Contains("placed flag"), $"the brush on a flag layer goes to the map layer, or is refused: {vm.SelectedLayer?.Name}, {vm.StatusMessage}");
        Check(vm.Overlay?.Frame == null, "handles hidden with another tool");
        // drag from the library and drop on the map
        vm.SelectToolByKey("G");
        var lc = vm.Document.History.Done.Count;
        vm.LibraryDragOver(vm.FlagCards[0].Entry, 5000, 2000, true);
        Check(vm.Overlay?.Preview != null, "dragging a library flag over the map previews it");
        vm.LibraryDragOver(vm.FlagCards[0].Entry, 0, 0, false);
        Check(vm.Overlay?.Preview == null, "preview leaves when the pointer leaves the map");
        vm.LibraryDrop(vm.FlagCards[0].Entry, 5000, 2000, true);
        var dropped = vm.CurrentFlag!;
        if (dropped.Flag == null) throw new Exception("not dropped");
        Check(dropped.Flag != null && Math.Abs(dropped.Flag.Rect.Left + dropped.Flag.Rect.Width / 2.0 - 5000) <= 1 && vm.Document.History.Done.Count == lc + 1, $"dropping places the flag there (one step) {dropped.Flag?.Rect} {vm.Document.History.Done.Count - lc}");
        vm.LibraryDrop(vm.FlagCards[0].Entry, 0, 0, false);
        Check(vm.Document.History.Done.Count == lc + 1, "dropping outside the map places nothing");
        // look: frame, names; undoable
        vm.FlagFrame = 3;
        Check(vm.Document.Settings.FlagFramePct == 3 && vm.Document.History.Last!.Name == "Flag Frame", "frame width is an undo step saved in the map");
        vm.FlagFrame = 4;
        var fc2 = vm.Document.History.Done.Count;
        vm.UndoCommand.Execute(null);
        Check(vm.FlagFrame == 5 && vm.Document.History.Done.Count == fc2 - 1, "quick frame clicks are one step; undo restores 5 %");
        vm.FlagNames = false;
        Check(vm.Document.Settings.FlagNames == false, "names can be switched off");
        vm.UndoCommand.Execute(null);
        Check(vm.FlagNames, "undo switches names back on");
        // the selected flag's name, per language
        Check(vm.FlagNameText == "Egypt", $"name box shows the English name ({vm.FlagNameText})");
        vm.FlagNameText = "Kingdom of Egypt";
        Check(dropped.Flag!.NameEn == "Kingdom of Egypt", "typing renames the flag");
        vm.UndoCommand.Execute(null);
        Check(dropped.Flag.NameEn == "Egypt", "undo takes the name back");
        vm.IsArabic = true;
        Check(vm.FlagNameLabel == "Name (AR)" && vm.FlagNameText == "", "AR shows the Arabic name box");
        vm.FlagNameText = "مصر";
        Check(dropped.Flag.NameAr == "مصر" && dropped.Flag.NameEn == "Egypt", "Arabic name set separately");
        vm.IsEnglish = true;
        // Esc lets go of the picked flag
        vm.SelectToolByKey("G");
        vm.CancelPending();
        Check(vm.PickedFlag == null, "Esc drops the picked flag");
        Directory.Delete(root, true);
        return fails;
    }
}

/// <summary>Labels (Phase 3): shaping, straight and curved drawing, groups, the Text tool, undo, saving.</summary>
static class LabelTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
    private static SKColor Px(TileBuffer b, int x, int y)
    {
        var t = b.GetTile(x / 512, y / 512, false);
        return t == null ? SKColors.Transparent : t.GetPixel(x % 512, y % 512);
    }
    private static int Ink(TileBuffer b, SKRectI area)
    {
        var k = 0;
        for (var y = area.Top; y < area.Bottom; y++) for (var x = area.Left; x < area.Right; x++) if (Px(b, x, y).Alpha > 128) k++;
        return k;
    }

    public static int Engine()
    {
        fails = 0;
        var styles = new Dictionary<LabelGroup, LabelStyle> { [LabelGroup.States] = LabelStyle.DefaultFor(LabelGroup.States) with { Font = "DejaVu Sans" } };
        var l = new MapLabel { TextEn = "EGYPT", TextAr = "مصر", Group = LabelGroup.States, X = 1000, Y = 600 };
        var st = LabelRender.StyleOf(styles, l.Group);
        var b = LabelRender.Bounds(l, st, false);
        Check(b.Width > 100 && b.Height > 30 && b.Left < 1000 && b.Right > 1000 && b.Top < 600 && b.Bottom > 600, $"straight label centred on its point: {b}");
        var buf = new TileBuffer(4000, 2000);
        var list = new List<MapLabel> { l };
        LabelRender.Render(buf, list, styles, false);
        var inkEn = Ink(buf, b);
        Check(inkEn > 300, $"English label drawn ({inkEn} px)");
        Check(Ink(buf, SKRectI.Create(0, 0, 900, 500)) == 0, "nothing drawn far from the label");
        LabelRender.Render(buf, list, styles, true);
        var bAr = LabelRender.Bounds(l, st, true);
        var inkAr = Ink(buf, bAr);
        Check(inkAr > 100 && inkAr != inkEn, $"ENG | AR switch draws the Arabic text ({inkAr} px)");
        // turned label
        l.Angle = 90;
        var bt = LabelRender.Bounds(l, st, false);
        Check(bt.Height > bt.Width, $"a label turned 90 degrees is tall: {bt}");
        l.Angle = 0;
        // curved label: Arabic stays one shaped run laid along the curve
        var c = new MapLabel { TextEn = "MEDITERRANEAN SEA", TextAr = "البحر المتوسط", Group = LabelGroup.States, X = 2000, Y = 1000 };
        c.Curve = MapLabel.DefaultCurve(2000, 1000, 600);
        Check(c.IsCurved && c.Curve[3] < 1000, "default curve bends upwards through the middle handle");
        var cl = new List<MapLabel> { c };
        var cb = new TileBuffer(4000, 2000);
        LabelRender.Render(cb, cl, styles, true);
        var cbx = LabelRender.Bounds(c, st, true);
        Check(Ink(cb, cbx) > 200, "curved Arabic label drawn");
        // ink near the ends sits lower than in the middle (the text follows the arc)
        int RowOfInk(int x0, int x1)
        {
            for (var y = cbx.Top; y < cbx.Bottom; y++) for (var x = x0; x < x1; x++) if (Px(cb, x, y).Alpha > 128) return y;
            return int.MaxValue;
        }
        LabelRender.Render(cb, cl, styles, false);
        var topMid = RowOfInk(1990, 2010);
        var topEnd = RowOfInk(1760, 1790);
        Check(topMid < topEnd, $"curved text follows the arc (middle top {topMid}, end top {topEnd})");
        // reversed curve (end left of start) is still drawn left to right, not upside down
        var r = c.Copy(); r.Curve = [c.Curve[4], c.Curve[5], c.Curve[2], c.Curve[3], c.Curve[0], c.Curve[1]];
        var rb = new TileBuffer(4000, 2000);
        LabelRender.Render(rb, [r], styles, false);
        var same = 0; var diff = 0;
        for (var y = cbx.Top; y < cbx.Bottom; y += 2) for (var x = cbx.Left; x < cbx.Right; x += 2) { if ((Px(rb, x, y).Alpha > 128) == (Px(cb, x, y).Alpha > 128)) same++; else diff++; }
        Check(diff < same / 50, $"a curve drawn right to left gives the same text ({diff} of {same + diff} differ)");
        // outline and shadow of the year stamp
        var y1945 = new MapLabel { TextEn = "1945", Group = LabelGroup.YearStamp, X = 300, Y = 300 };
        var ys = LabelStyle.DefaultFor(LabelGroup.YearStamp) with { Font = "DejaVu Sans" };
        Check(ys.Bold && ys.Italic && ys.Outline && ys.Shadow, "year stamp default: bold italic, outline and shadow");
        var yb = new TileBuffer(1000, 1000);
        LabelRender.Render(yb, [y1945], new Dictionary<LabelGroup, LabelStyle> { [LabelGroup.YearStamp] = ys }, false);
        var area = LabelRender.Bounds(y1945, ys, false);
        int white = 0, black = 0;
        for (var yy = area.Top; yy < area.Bottom; yy++) for (var xx = area.Left; xx < area.Right; xx++)
        {
            var p = Px(yb, xx, yy);
            if (p.Alpha > 250 && p.Red > 240 && p.Green > 240) white++;
            if (p.Alpha > 250 && p.Red < 20) black++;
        }
        Check(white > 500 && black > 200, $"white letters with a black outline ({white} white, {black} black)");
        // undo command restores the list
        var cmdList = new List<MapLabel> { l.Copy() };
        var before = LabelsCommand.Snapshot(cmdList);
        cmdList[0].X += 50;
        var redraws = 0;
        var cmd = new LabelsCommand("Move Label", cmdList, before, LabelsCommand.Snapshot(cmdList), () => redraws++);
        cmd.Undo();
        Check(cmdList[0].X == 1000 && redraws == 1, "LabelsCommand undo restores the label");
        cmd.Redo();
        Check(cmdList[0].X == 1050 && redraws == 2, "and redo moves it again");
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        AppSettings.Dir = Path.Combine(Path.GetTempPath(), "labeltest-" + Guid.NewGuid().ToString("N")[..6]);
        var vm = new MainWindowViewModel();
        vm.SelectToolByKey("T");
        vm.FontName = "DejaVu Sans"; // Segoe UI is not on Linux
        var era = vm.ActiveEra!;
        var steps = vm.Document.History.Done.Count;
        bool? focus = null;
        vm.LabelTextFocusRequested += a => focus = a;
        vm.PointerDown(3000, 2000, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.HasSelectedLabel && focus == false, "a click starts a label and asks for the English box");
        var layer = era.Children.FirstOrDefault(n => n.Labels != null);
        Check(layer != null && era.Children[0] == layer && layer.Role == LayerRole.Labels, "a Labels layer appears at the top of the active era");
        Check(vm.Document.History.Done.Count == steps, $"no step until text is typed: {string.Join(", ", vm.Document.History.Done.Skip(steps).Select(c => c.Name))}");
        vm.LabelTextEn = "E";
        vm.LabelTextEn = "EG";
        vm.LabelTextEn = "EGYPT";
        Check(vm.Document.History.Last!.Name == "Add Label" && vm.Document.History.Done.Count == steps + 1, $"first letter makes one Add Label step, then typing merges ({vm.Document.History.Done.Count - steps})");
        var lab = layer!.Labels![0];
        Check(Ink(layer.Pixels!, LabelRender.Bounds(lab, LabelRender.StyleOf(vm.Document.Settings.LabelStyles, lab.Group), false)) > 200, "the label is drawn on its layer");
        vm.LabelTextAr = "مصر";
        Check(lab.TextAr == "مصر" && lab.TextEn == "EGYPT", "Arabic text kept beside the English one");
        // Enter finishes; an empty new label disappears
        vm.EnterPressed();
        Check(!vm.HasSelectedLabel, "Enter lets go of the label");
        vm.PointerDown(500, 500, false, KeyModifiers.None); vm.PointerUp();
        var n0 = layer.Labels.Count;
        vm.CancelPending();
        Check(layer.Labels.Count == n0 - 1, "a label left empty is removed");
        // select by click, drag to move
        vm.PointerDown(3000, 2000, false, KeyModifiers.None);
        vm.PointerDrag(3100, 2050);
        vm.PointerUp();
        Check(lab.X == 3100 && lab.Y == 2050 && vm.Document.History.Last!.Name == "Move Label", "dragging a label moves it (one step)");
        vm.UndoCommand.Execute(null);
        lab = layer.Labels[0];
        Check(lab.X == 3000 && lab.Y == 2000, "undo puts it back");
        // the label is selected again by clicking it
        vm.PointerDown(3000, 2000, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.HasSelectedLabel, "click selects it");
        // group style: size changes every label of the group, undoable
        var b0 = LabelRender.Bounds(layer.Labels[0], LabelRender.StyleOf(vm.Document.Settings.LabelStyles, LabelGroup.States), false);
        vm.FontSize = 80;
        var b1 = LabelRender.Bounds(layer.Labels[0], LabelRender.StyleOf(vm.Document.Settings.LabelStyles, LabelGroup.States), false);
        Check(b1.Width > b0.Width * 1.5 && vm.Document.History.Last!.Name == "Label Size", $"group size makes the label bigger ({b0.Width} to {b1.Width})");
        vm.UndoCommand.Execute(null);
        Check(vm.FontSize == 40, "undo brings the size back in the bar");
        // switch to curved
        vm.TextPathIndex = 1;
        Check(layer.Labels[0].IsCurved, "Path: Curved bends the selected label");
        Check(vm.Overlay?.Handles.Count == 3, "a curved label shows 3 handles");
        // per-label scale
        vm.LabelScale = 50;
        Check(layer.Labels[0].Scale == 50, "per-label size");
        // language switch redraws
        vm.IsArabic = true;
        Check(Ink(layer.Pixels!, SKRectI.Create(0, 0, 4000, 4000)) > 50, "AR draws the Arabic text");
        vm.IsEnglish = true;
        // delete
        vm.DeletePressed();
        Check(layer.Labels.Count == 0, "Delete removes the selected label");
        vm.UndoCommand.Execute(null);
        Check(layer.Labels.Count == 1, "undo brings it back");
        // save / open keeps labels and group styles
        vm.FontSize = 55;
        var path = Path.Combine(AppSettings.Dir, "labels.midad");
        Directory.CreateDirectory(AppSettings.Dir);
        DocumentIO.SaveMidad(vm.Document, path);
        var back = DocumentIO.LoadMidad(path);
        var bl = back.AllNodes().First(n => n.Labels != null);
        Check(bl.Labels!.Count == 1 && bl.Labels[0].TextAr == "مصر" && bl.Labels[0].IsCurved && bl.Labels[0].Scale == 50, "labels saved with text, curve and size");
        Check(back.Settings.LabelStyles?[LabelGroup.States].Size == 55, "group styles saved in the map");
        // Clone Era copies labels
        var copy = era.Clone(null);
        var cl = copy.Children.First(n => n.Labels != null);
        Check(cl.Labels!.Count == 1 && cl.Labels[0] != layer.Labels[0], "Clone Era copies the labels");
        // painting on the Labels layer is refused
        vm.SelectedLayer = layer;
        vm.SelectToolByKey("B");
        vm.PointerDown(10, 10, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.SelectedLayer != layer ? vm.SelectedLayer?.Labels == null : vm.StatusMessage.Contains("labels"), $"the brush on the Labels layer goes to the map layer, or is refused: {vm.SelectedLayer?.Name}, {vm.StatusMessage}");
        Directory.Delete(AppSettings.Dir, true);
        return fails;
    }
}

/// <summary>Nations: the territory colour under a placed flag, the Nations list, flag names (country / official), saving.</summary>
static class NationTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    private static void Fill(TileBuffer b, SKRectI r, SKColor c) =>
        b.DrawRegion(r, cv => { using var p = new SKPaint { Color = c, IsAntialias = false }; cv.DrawRect(r.Left, r.Top, r.Width, r.Height, p); });

    public static int Engine()
    {
        fails = 0;
        var sea = SKColor.Parse("#34587C");
        var ussr = SKColor.Parse("#C84B3C");
        var poland = SKColor.Parse("#E8D27A");
        var map = new TileBuffer(2000, 1000);
        Fill(map, SKRectI.Create(0, 0, 2000, 1000), sea);
        Fill(map, SKRectI.Create(400, 300, 700, 500), poland);   // small part of the box
        Fill(map, SKRectI.Create(480, 300, 700, 500), ussr);     // most of the box
        Fill(map, SKRectI.Create(470, 300, 10, 500), SKColors.Black); // 10 px border
        Fill(map, SKRectI.Create(495, 300, 4, 500), SKColors.Red);    // frontline
        RenderLayer[] layers = [new RenderLayer(map, 255, SKBlendMode.SrcOver)];
        // the flag box straddles sea, Poland, black and red borders, and mostly USSR (a box over tile edges too)
        var c = NationColor.Learn(layers, 2000, 1000, SKRectI.Create(440, 280, 160, 100), sea);
        Check(c == ussr, $"most common land colour wins, borders and sea skipped ({c})");
        // only borders and sea in the box: the box three times as large finds the land
        var c2 = NationColor.Learn(layers, 2000, 1000, SKRectI.Create(470, 250, 10, 40), sea);
        Check(c2 != null && c2 != SKColors.Black && c2 != sea, $"box with only border / sea looks a little wider ({c2})");
        Check(NationColor.Learn(layers, 2000, 1000, SKRectI.Create(1500, 50, 100, 60), sea) == null, "a flag in the open sea has no colour");
        // see-through map (no base layer): the empty background is the sea
        var bare = new TileBuffer(2000, 1000);
        Fill(bare, SKRectI.Create(1000, 500, 300, 300), ussr);
        Check(NationColor.Learn([new RenderLayer(bare, 255, SKBlendMode.SrcOver)], 2000, 1000, SKRectI.Create(950, 450, 120, 80), sea) == ussr,
            "on a map without a sea layer, the background is not a nation");
        // Border-Lock colours the user added are borders too
        BorderLock.SetCustom([0xFF000000u | 0xC84B3Cu]);
        Check(NationColor.Learn(layers, 2000, 1000, SKRectI.Create(440, 280, 160, 100), sea) == poland, "a Border-Lock colour never counts");
        BorderLock.SetCustom([]);
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "nations-" + Guid.NewGuid().ToString("N")[..6]);
        var lib = Path.Combine(root, "flags", "Egypt");
        Directory.CreateDirectory(lib);
        using (var bmp = new SKBitmap(300, 200))
        {
            bmp.Erase(SKColors.Green);
            using var img = SKImage.FromBitmap(bmp);
            File.WriteAllBytes(Path.Combine(lib, "Egypt_1922.png"), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }
        // the library index with the flag's names (as the Flags workspace saves it)
        File.WriteAllText(Path.Combine(root, "flags", FlagLibrary.IndexFile), System.Text.Json.JsonSerializer.Serialize(new List<FlagEntry> { new()
        {
            File = "Egypt/Egypt_1922.png", Name = "Egypt", Year = 1922, ShortEn = "Egypt", ShortAr = "مصر",
            OfficialEn = "Kingdom of Egypt", OfficialAr = "المملكة المصرية",
        } }));
        AppSettings.Dir = root;
        var vm = new MainWindowViewModel();
        vm.SetLibraryFolder(Path.Combine(root, "flags"));
        vm.SelectToolByKey("G");
        vm.ShowFlags();
        vm.PickedFlag = vm.FlagCards[0];
        vm.FlagHeight = 100;
        // the demo map: land #ABA194 around (7000, 3000), open sea at (1000, 1000)
        vm.PointerDown(7000, 3000, false, KeyModifiers.None); vm.PointerUp();
        var land = vm.CurrentFlag!;
        Check(land.Flag!.Color == SKColor.Parse("#ABA194"), $"placing a flag learns the land colour under it ({land.Flag.Color})");
        vm.PointerDown(1000, 1000, false, KeyModifiers.None); vm.PointerUp();
        var wet = vm.CurrentFlag!;
        Check(wet.Flag!.Color == null, "a flag in the sea learns nothing");
        // drag it onto land: the colour follows
        vm.PointerDown(1000, 1000, false, KeyModifiers.None);
        vm.PointerDrag(6500, 3500);
        vm.PointerUp();
        Check(wet.Flag.Color == SKColor.Parse("#ABA194"), $"moving a flag onto land learns its colour ({wet.Flag.Color})");
        vm.UndoCommand.Execute(null);

        // the Nations list
        Check(vm.Nations.Count() == 0, "the list is only built when it is shown");
        vm.ShowNations = true;
        Check(vm.Nations.Count() == 2 && vm.NationCount == "2 flags", $"Nations lists both flags ({vm.Nations.Count()}, {vm.NationCount})");
        Check(vm.Nations.Count(r => r.HasColor) == 1 && vm.Nations.First(r => r.HasColor).Hex == "#ABA194", "rows carry the territory colour");
        Check(vm.Nations.All(r => r.Thumb != null && r.Era == "1945" && r.Name == "Egypt"), "rows have a mini flag, the name and the era");
        vm.NationFilter = "aba194";
        Check(vm.Nations.Count() == 1 && vm.NationCount == "1 of 2 flags", "search finds a colour code");
        vm.NationFilter = "مصر";
        Check(vm.Nations.Count() == 2, "search finds Arabic names");
        vm.NationFilter = "france";
        Check(vm.Nations.Count() == 0, "search for another nation finds nothing");
        vm.ClearNationFilterCommand.Execute(null);
        double cx = 0, cy = 0;
        vm.CenterRequested += (x, y) => { cx = x; cy = y; };
        vm.SelectToolByKey("B");
        vm.GoToNation(land);
        Check(vm.CurrentFlag == land && vm.SelectedTool.Kind == ToolKind.Flag && vm.Overlay?.Frame != null, "clicking a row selects the flag with the Flag tool");
        Check(Math.Abs(cx - 7000) <= 1 && Math.Abs(cy - 3000) <= 1, $"and centres the view on it ({cx}, {cy})");
        Check(vm.Nations.Single(r => r.IsCurrent).Ref == land, "its row is marked");

        // right-click a flag on the map: selected, menu asked for
        FlagRef? menuFor = null;
        vm.FlagMenuRequested += n => menuFor = n;
        vm.PointerDown(1000, 1000, true, KeyModifiers.None); vm.PointerUp();
        Check(menuFor == wet && vm.CurrentFlag == wet, "right-click on a flag selects it and opens its menu");
        menuFor = null;
        vm.PointerDown(12000, 7000, true, KeyModifiers.None); vm.PointerUp();
        Check(menuFor == null, "right-click on empty map opens no flag menu");

        // names: country / official / acronym
        Check(vm.NameKindOf(land.Flag) == "short", "a new flag shows its country name");
        vm.SetFlagNameKind(land, "official");
        Check(land.Flag.NameEn == "Kingdom of Egypt" && land.Flag.NameAr == "المملكة المصرية" && vm.NameKindOf(land.Flag) == "official", "switch one flag to its official state name");
        Check(vm.Nations.Any(r => r.Name == "Kingdom of Egypt"), "the list follows the new name");
        vm.SetFlagNameKind(land, "acronym");
        Check(land.Flag.NameEn == "Kingdom of Egypt", "no acronym in the library: nothing changes");
        vm.UndoCommand.Execute(null);
        Check(land.Flag.NameEn == "Egypt" && land.Flag.NameAr == "مصر", "undo brings the country name back");
        var steps = vm.Document.History.Done.Count;
        vm.AllNamesKindCommand.Execute("official");
        Check(land.Flag.NameEn == "Kingdom of Egypt" && wet.Flag.NameEn == "Kingdom of Egypt" && vm.Document.History.Done.Count == steps + 1, "All names: Official renames every flag in one step");
        vm.IsArabic = true;
        Check(vm.Nations.All(r => r.Name == "المملكة المصرية"), "AR shows the Arabic names in the list");
        vm.IsEnglish = true;
        vm.AllNamesKindCommand.Execute("short");
        Check(land.Flag.NameEn == "Egypt" && wet.Flag.NameEn == "Egypt", "All names: Country switches back");

        // paint with its colour
        vm.UseNationColor(land);
        Check(vm.PrimaryColor == Avalonia.Media.Color.Parse("#ABA194"), "Paint with its colour sets the primary colour");

        // repaint the territory, read again
        var map = vm.Document.AllNodes().First(n => n.Role == LayerRole.EraMap).Pixels!;
        Fill(map, SKRectI.Create(6800, 2800, 400, 400), SKColor.Parse("#C84B3C"));
        vm.RelearnNationColor(land);
        Check(land.Flag.Color == SKColor.Parse("#C84B3C"), "Read its colour again sees the repainted land");

        // a flag in a hidden era keeps its own era's colour
        vm.CloneEraCommand.Execute(null);
        var newEra = vm.ActiveEra!;
        var oldEra = vm.EraLayers.First(e => e != newEra);
        var newMap = newEra.Children.First(n => n.Role == LayerRole.EraMap).Pixels!;
        Fill(newMap, SKRectI.Create(6800, 2800, 400, 400), SKColor.Parse("#4A6B4E"));
        var cloned = vm.AllFlags().First(r => r.Node.Parent == newEra && r.Flag.Rect == land.Flag.Rect);
        vm.ShowNations = false; vm.ShowNations = true; // reopening reads every flag again
        Check(cloned.Flag!.Color == SKColor.Parse("#4A6B4E") && land.Flag.Color == SKColor.Parse("#C84B3C"),
            $"each era's flags read their own era's map ({cloned.Flag.Color}, {land.Flag.Color}, old era shown: {oldEra.IsVisible})");
        Check(vm.Nations.Count() == 4 && vm.NationGroups.Count == 2 && vm.NationGroups[0].Era == newEra && vm.NationGroups[0].IsActive, $"one group per era, newest first ({vm.Nations.Count()}, {vm.NationGroups[0].Title})");
        // only shown layers: the hidden era's flags leave the list
        vm.OnlyShownLayers = true;
        Check(vm.NationGroups.Count == 1 && vm.NationGroups[0].Era == newEra && vm.NationCount == "2 of 4 flags", $"only shown layers lists only the shown era ({vm.NationCount})");
        vm.OnlyShownLayers = false;
        vm.NationGroups[1].IsExpanded = false;
        vm.RefreshNations();
        Check(!vm.NationGroups[1].IsExpanded && vm.NationGroups[0].IsExpanded, "a folded era stays folded");
        vm.NationGroups[1].IsExpanded = true;
        // the tabs
        Check(vm.PanelTab == 2, "Nations is the third tab");
        vm.PanelTab = 1;
        Check(!vm.ShowNations && vm.IsGlobalView && vm.PanelTab == 1, "Global Stack tab");
        vm.PanelTab = 0;
        Check(vm.IsErasView && vm.PanelTab == 0, "Eras tab");
        vm.PanelTab = 2;

        // delete
        vm.DeleteFlag(wet);
        Check(!wet.List.Contains(wet.Flag) && vm.Nations.Count() == 3, "Delete flag removes it from the map and the list");

        // saved in the map
        var path = Path.Combine(root, "n.midad");
        DocumentIO.SaveMidad(vm.Document, path);
        using var back = DocumentIO.LoadMidad(path);
        var colours = back.AllNodes().Where(n => n.PlacedFlags != null).SelectMany(n => n.PlacedFlags!).Select(f => f.Color).ToList();
        Check(colours.Contains(SKColor.Parse("#C84B3C")) && colours.Contains(SKColor.Parse("#4A6B4E")), "territory colours are saved in the .midad");
        Directory.Delete(root, true);
        return fails;
    }
}

/// <summary>Batch export (Phase 4): eras x ENG / AR, each era drawn alone, flags / labels in the language, glow per era, no references.</summary>
static class BatchTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
    private static readonly Avalonia.Media.Color Clear = Avalonia.Media.Colors.Transparent;

    private static void Fill(TileBuffer b, SKRectI r, SKColor c) =>
        b.DrawRegion(r, cv => { using var p = new SKPaint { Color = c, IsAntialias = false }; cv.DrawRect(r.Left, r.Top, r.Width, r.Height, p); });

    public static readonly SKColor Land1939 = SKColor.Parse("#C84B3C"), Land1945 = SKColor.Parse("#4A6B4E"), Sea = SKColor.Parse("#34587C");

    /// <summary>
    /// 1200 x 800 map: sea base; era 1939 (red land with a black border line at x 600..609, a Flags layer and a Labels layer);
    /// era 1945 (green land, no border, a 50% blue reference layer); a Glow layer in the Global Stack.
    /// Shown now: 1945 only, the way a user leaves it after working on the newest era.
    /// </summary>
    public static CanvasDocument MakeDoc()
    {
        var doc = new CanvasDocument(1200, 800) { Background = SKColors.White };
        var baseLayer = new LayerNode("Base Ocean", LayerRole.Base, Clear) { Pixels = doc.NewBuffer() };
        Fill(baseLayer.Pixels, SKRectI.Create(0, 0, 1200, 800), Sea);
        doc.Globals.Add(new LayerNode("Border Glow", LayerRole.Glow, Clear) { Pixels = doc.NewBuffer(), Glow = new GlowSettings { Radius = 6 } });
        doc.Globals.Add(baseLayer);

        var e45 = new LayerNode("1945", LayerRole.EraFolder, Clear);
        var m45 = new LayerNode("Political Fills & Borders", LayerRole.EraMap, Clear, e45) { Pixels = doc.NewBuffer() };
        Fill(m45.Pixels, SKRectI.Create(100, 100, 1000, 600), Land1945);
        var r45 = new LayerNode("scan.ref", LayerRole.Reference, Clear, e45) { Pixels = doc.NewBuffer() };
        Fill(r45.Pixels, SKRectI.Create(0, 0, 1200, 800), SKColors.Blue);
        e45.Children.Add(r45);
        e45.Children.Add(m45);

        var e39 = new LayerNode("1939", LayerRole.EraFolder, Clear) { IsVisible = false };
        var m39 = new LayerNode("Political Fills & Borders", LayerRole.EraMap, Clear, e39) { Pixels = doc.NewBuffer() };
        Fill(m39.Pixels, SKRectI.Create(100, 100, 1000, 600), Land1939);
        Fill(m39.Pixels, SKRectI.Create(600, 100, 10, 600), SKColors.Black);
        var labels = new LayerNode("Labels", LayerRole.Labels, Clear, e39) { Pixels = doc.NewBuffer(),
            Labels = [new MapLabel { TextEn = "GERMANY", TextAr = "ألمانيا", X = 350, Y = 400, Group = LabelGroup.States }] };
        using (var bmp = new SKBitmap(90, 60)) { bmp.Erase(SKColors.Yellow); using var img = SKImage.FromBitmap(bmp);
            var pic = new FlagPicture(img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
            var flags = new LayerNode("Flags", LayerRole.Flags, Clear, e39) { Pixels = doc.NewBuffer(),
                PlacedFlags = [new PlacedFlag(pic) { Rect = SKRectI.Create(800, 300, 90, 60), NameEn = "Germany", NameAr = "ألمانيا" }] };
            e39.Children.Add(flags); }
        e39.Children.Add(labels);
        e39.Children.Add(m39);

        doc.Eras.Add(e45);
        doc.Eras.Add(e39);
        doc.Layer = m45.Pixels;
        doc.RebuildStack();
        return doc;
    }

    private static SKBitmap Read(string path) => SKBitmap.Decode(path);

    private static int Differ(SKBitmap a, SKBitmap b, SKRectI r)
    {
        var n = 0;
        for (var y = r.Top; y < r.Bottom; y++) for (var x = r.Left; x < r.Right; x++) if (a.GetPixel(x, y) != b.GetPixel(x, y)) n++;
        return n;
    }

    public static int Engine()
    {
        fails = 0;
        Check(BatchExport.FileName("1939", false) == "1939_ENG.png" && BatchExport.FileName("1939", true) == "1939_AR.png", "file names 1939_ENG / 1939_AR");
        Check(BatchExport.FileName("1938: Sudeten?", true) == "1938_ Sudeten__AR.png", $"bad file name characters replaced ({BatchExport.FileName("1938: Sudeten?", true)})");
        var doc = MakeDoc();
        var dir = Path.Combine(Path.GetTempPath(), "batch-" + Guid.NewGuid().ToString("N")[..6]);
        var plan = BatchExport.Plan(doc.Eras, true, true, dir, "Europe");
        Check(plan.Select(j => Path.GetFileName(j.Path)).SequenceEqual(["1945_ENG.png", "1945_AR.png", "1939_ENG.png", "1939_AR.png"]), "plan: every ticked era in ENG and AR");
        var twice = BatchExport.Plan([doc.Eras[0], doc.Eras[0]], true, false, dir, "Europe");
        Check(Path.GetFileName(twice[1].Path) == "1945 (2)_ENG.png", "two eras with the same name never overwrite each other");
        Check(BatchExport.Plan([null], false, true, dir, "Europe").Single().Path.EndsWith("Europe_AR.png"), "a map without eras uses the map's name");

        var visBefore = doc.AllNodes().Select(n => n.IsVisible).ToList();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        BatchExport.Run(doc, plan, new FlagLook(), null);
        Console.WriteLine($"     4 pictures of 1200 x 800 in {sw.ElapsedMilliseconds} ms");
        Check(plan.All(j => File.Exists(j.Path)) && !Directory.GetFiles(dir, "*.part").Any(), "four PNGs written, no .part left");
        Check(doc.AllNodes().Select(n => n.IsVisible).SequenceEqual(visBefore), "the map's own eye states are untouched");

        using var e45 = Read(plan[0].Path); using var a45 = Read(plan[1].Path);
        using var e39 = Read(plan[2].Path); using var a39 = Read(plan[3].Path);
        Check(e45.GetPixel(200, 200) == Land1945, $"1945 picture shows 1945, reference layer left out ({e45.GetPixel(200, 200)})");
        Check(e45.GetPixel(20, 20) == Sea, "1945 picture: base sea, no blue reference over it");
        Check(e39.GetPixel(200, 200) == Land1939, $"1939 picture shows 1939 although it is hidden now ({e39.GetPixel(200, 200)})");
        Check(e39.GetPixel(845, 330) == SKColors.Yellow, "1939 flag drawn");
        Check(e45.GetPixel(845, 330) == Land1945, "1939 flag not in the 1945 picture");
        var labelBox = SKRectI.Create(150, 340, 400, 120);
        Check(Differ(e39, a39, labelBox) > 200, "label differs between 1939_ENG and 1939_AR");
        Check(Differ(e39, a39, SKRectI.Create(780, 200, 130, 100)) > 50, "flag name differs between ENG and AR");
        Check(Differ(e45, a45, SKRectI.Create(0, 0, 1200, 800)) == 0, "1945 has no text: ENG and AR pictures are equal");
        // glow: next to the 1939 border only (the live glow is computed for 1945, shown now, which has none)
        var nearBorder = e39.GetPixel(614, 400);
        Check(nearBorder != Land1939, $"1939 picture: glow beside the black border ({nearBorder})");
        Check(e39.GetPixel(640, 400) == Land1939, "glow fades away from the border");
        Check(e45.GetPixel(614, 400) == Land1945, "1945 picture: no glow (no border there)");

        // a plain Export PNG never includes reference layers either
        var one = Path.Combine(dir, "single.png");
        DocumentIO.ExportPng(doc, one);
        using (var single = Read(one)) Check(single.GetPixel(20, 20) == Sea && single.GetPixel(200, 200) == Land1945, "Export PNG leaves the reference layer out");
        Check(doc.Stack.Length > doc.ExportStack().Length, "the screen still shows the reference layer");
        Directory.Delete(dir, true);
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "batchvm-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        AppSettings.Dir = root;
        var file = Path.Combine(root, "Europe.midad");
        DocumentIO.SaveMidad(MakeDoc(), file);
        var vm = new MainWindowViewModel();
        void Wait(Task t)
        {
            using var cts = new CancellationTokenSource();
            t.ContinueWith(_ => cts.Cancel());
            Avalonia.Threading.Dispatcher.UIThread.MainLoop(cts.Token);
        }
        Wait(vm.OpenAsync(file));
        var dlg = vm.NewBatchExport();
        Check(dlg.Folder == root, $"folder starts at the map's folder ({dlg.Folder})");
        Check(dlg.Eras.Select(e => e.Name).SequenceEqual(["1945", "1939"]) && dlg.Eras.All(e => e.IsChecked), "every era listed and ticked");
        Check(dlg.CanExport && dlg.Summary.StartsWith("4 PNGs"), $"summary: {dlg.Summary.Split('\n')[0]}");
        dlg.NoErasCommand.Execute(null);
        Check(!dlg.CanExport && dlg.Summary.Contains("era"), "no era ticked: Export is off");
        dlg.Eras[1].IsChecked = true;
        dlg.English = false;
        Check(dlg.CanExport && dlg.Summary.StartsWith("1 PNG: 1939_AR.png"), $"one era, Arabic only: {dlg.Summary.Split('\n')[0]}");
        dlg.Arabic = false;
        Check(!dlg.CanExport, "no language ticked: Export is off");
        dlg.Arabic = true; dlg.English = true;
        var outDir = Path.Combine(root, "out");
        dlg.Folder = outDir;
        var history = vm.Document.History.Done.Count;
        Wait(vm.BatchExportAsync(dlg));
        Check(File.Exists(Path.Combine(outDir, "1939_ENG.png")) && File.Exists(Path.Combine(outDir, "1939_AR.png")) && !File.Exists(Path.Combine(outDir, "1945_ENG.png")),
            "only the ticked era is written, in both languages");
        Check(vm.StatusMessage.StartsWith("Exported 2 PNGs"), $"status: {vm.StatusMessage}");
        Check(vm.Document.History.Done.Count == history && vm.IsEnglish, "exporting changes nothing in the map (no history step, language kept)");
        Check(AppSettings.Load().BatchExportFolder == outDir, "the folder is remembered for next time");
        var again = vm.NewBatchExport();
        Check(again.Summary.Contains("1 already") || again.Summary.Contains("2 already"), $"files already there are mentioned: {again.Summary.Replace('\n', ' ')}");
        Directory.Delete(root, true);
        return fails;
    }
}

static class UpdateTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    public static int Tool()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N")[..6]);
        var entries = new List<FlagEntry>();
        void Add(string folder, string file, string name, int year, int w, SKColor c, string tags = "", int? to = null)
        {
            Directory.CreateDirectory(Path.Combine(root, "flags", folder));
            using var bmp = new SKBitmap(w, 200);
            bmp.Erase(c);
            using var img = SKImage.FromBitmap(bmp);
            File.WriteAllBytes(Path.Combine(root, "flags", folder, file), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
            entries.Add(new FlagEntry { File = folder + "/" + file, Name = name, Year = year, To = to, ShortEn = name, ShortAr = name + " ar", Tags = tags,
                OfficialEn = name == "Egypt" ? (year == 1922 ? "Kingdom of Egypt" : "Arab Republic of Egypt") : "" });
        }
        Add("Egypt", "Egypt_1922.png", "Egypt", 1922, 300, SKColors.Green);
        Add("Egypt", "Egypt_1984.png", "Egypt", 1984, 300, SKColors.Red);
        Add("Rhodesia", "Rhodesia_1968.png", "Rhodesia", 1968, 400, SKColors.Blue, "Rhodesia (1965-1979) | Zimbabwe", 1979);
        Add("Zimbabwe", "Zimbabwe_1980.png", "Zimbabwe", 1980, 400, SKColors.Yellow);
        Add("USSR", "USSR_1923.png", "USSR", 1923, 400, SKColors.DarkRed, "", 1991);
        File.WriteAllText(Path.Combine(root, "flags", FlagLibrary.IndexFile), System.Text.Json.JsonSerializer.Serialize(entries));
        AppSettings.Dir = root;
        var vm = new MainWindowViewModel();
        vm.SetLibraryFolder(Path.Combine(root, "flags"));
        vm.SelectToolByKey("G");
        vm.FlagHeight = 100;
        var era = vm.ActiveEra!;
        era.Name = "1970";
        FlagRef Place(string file, double x, double y) => vm.PlaceFlag(vm.Library.Entries.First(e => e.File == file), x, y)!;
        var egypt = Place("Egypt/Egypt_1922.png", 7000, 3000);
        vm.SetFlagNameKind(egypt, "official");
        var rhod = Place("Rhodesia/Rhodesia_1968.png", 5000, 4000);
        var ussr = Place("USSR/USSR_1923.png", 9000, 2000);
        var layer = egypt.Node;
        Check(rhod.Node == layer && ussr.Node == layer, "the three flags share the era's Flags layer");
        vm.RefreshFlagUpdates();
        Check(!layer.HasFlagUpdate, "1970: Rhodesia's 1968 flag is in use, Egypt 1922 too (no update button)");

        // clone the era and call it 2000
        vm.CloneEraCommand.Execute(null);
        var e2000 = vm.ActiveEra!;
        e2000.Name = "2000";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var copy = e2000.Children.First(n => n.PlacedFlags != null);
        Check(layer.Name == "Flags_1970" && copy.Name == "Flags_2000", $"Flags layers are named after their era's year, at once ({layer.Name}, {copy.Name})");
        Check(copy.HasFlagUpdate && !layer.HasFlagUpdate, $"the copy in 2000 shows the update button, the 1970 layer does not ({copy.FlagUpdateTip})");
        Check(copy.FlagUpdateTip!.Contains("1 more has no 2000 flag"), "the tip says USSR has no 2000 flag");
        var heightBefore = copy.PlacedFlags!.Select(f => f.Rect.Height).ToList();
        var centres = copy.PlacedFlags!.Select(f => (f.Rect.MidX, f.Rect.MidY)).ToList();
        var steps = vm.Document.History.Done.Count;
        var n = vm.UpdateFlags(copy);
        var flags = copy.PlacedFlags!;
        Check(n == 2 && vm.Document.History.Done.Count == steps + 1, $"two flags swapped in one undo step ({n})");
        Check(flags[0].Source == "Egypt/Egypt_1984.png" && flags[0].NameEn == "Arab Republic of Egypt", $"Egypt gets its 1984 flag, still with the official name ({flags[0].NameEn})");
        Check(flags[1].Source == "Zimbabwe/Zimbabwe_1980.png" && flags[1].NameEn == "Zimbabwe" && flags[1].Year == 1980, "Rhodesia becomes Zimbabwe");
        Check(flags[2].Source == "USSR/USSR_1923.png", "USSR has no 2000 flag and stays");
        Check(flags.Select(f => f.Rect.Height).SequenceEqual(heightBefore), "sizes are kept");
        Check(flags.Select(f => (f.Rect.MidX, f.Rect.MidY)).Zip(centres).All(p => Math.Abs(p.First.MidX - p.Second.MidX) <= 1 && Math.Abs(p.First.MidY - p.Second.MidY) <= 1), "places are kept");
        Check(PaintEngine.Sample(copy.Pixels!, 7000, 3000).Red > 200 && PaintEngine.Sample(copy.Pixels!, 7000, 3000).Green < 50, "the map shows the new picture");
        Check(layer.PlacedFlags![0].Source == "Egypt/Egypt_1922.png", "the 1970 layer is untouched");
        Check(!copy.HasFlagUpdate, "the button goes away");
        vm.UndoCommand.Execute(null);
        Check(copy.PlacedFlags![0].Source == "Egypt/Egypt_1922.png" && copy.HasFlagUpdate, "undo brings the old flags and the button back");
        vm.RedoCommand.Execute(null);
        Check(copy.PlacedFlags![1].NameEn == "Zimbabwe", "redo swaps them again");

        // a 1970 Flags layer moved into the 2000 era: renamed and offered the update at once
        var dup = layer.Clone(layer.Parent);
        layer.Parent!.Children.Insert(0, dup);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Check(dup.Name == "Flags_1970" && !dup.HasFlagUpdate, $"a copy in 1970 is Flags_1970 ({dup.Name})");
        vm.MoveNode(dup, e2000, MainWindowViewModel.DropPlace.Into);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Check(dup.Name == "Flags_2000" && dup.HasFlagUpdate, $"moved into 2000: renamed Flags_2000 with the update button ({dup.Name}, {dup.HasFlagUpdate})");
        vm.UndoCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Check(dup.Name == "Flags_1970" && dup.Parent == layer.Parent, $"undoing the move brings the old name back ({dup.Name})");

        // painting with the era folder selected goes to its shown map layer
        vm.SelectedLayer = e2000;
        var map = e2000.Children.First(c => c.Role == LayerRole.EraMap && c.Pixels != null);
        Check(vm.Document.Layer == map.Pixels, "selecting an era aims the tools at its map layer");
        vm.SelectToolByKey("B");
        var before = PaintEngine.Sample(map.Pixels!, 3000, 3000);
        vm.PointerDown(3000, 3000, false, KeyModifiers.None); vm.PointerDrag(3010, 3000); vm.PointerUp();
        var after = PaintEngine.Sample(map.Pixels!, 3000, 3000);
        Check(after != before && vm.SelectedLayer == map, $"the brush paints the era's map layer and selects it ({before} to {after})");
        map.IsVisible = false;
        vm.SelectedLayer = e2000;
        vm.PointerDown(3500, 3500, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.StatusMessage.Contains("no shown map layer") || e2000.Children.Any(c => c != map && c.Role == LayerRole.EraMap && c.IsVisible), $"no shown map layer: painting is refused ({vm.StatusMessage})");
        Directory.Delete(root, true);
        return fails;
    }
}

/// <summary>Annexing (Bucket, Fill: Annex): the piece takes the nation's colour and the old border between them goes.</summary>
static class AnnexTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
    private static void Fill(TileBuffer b, SKRectI r, SKColor c) =>
        b.DrawRegion(r, cv => { using var p = new SKPaint { Color = c, IsAntialias = false }; cv.DrawRect(r.Left, r.Top, r.Width, r.Height, p); });

    public static readonly SKColor Sea = SKColor.Parse("#34587C"), A = SKColor.Parse("#4A6B4E"), B = SKColor.Parse("#D4AF37"),
        C = SKColor.Parse("#8E5A9B"), E = SKColor.Parse("#C84B3C");

    /// <summary>Sea; land 100..1100 x 100..700 with a 3 px black coast: A left, B middle top, E middle bottom, C right; 9 px black borders.</summary>
    public static void Draw(TileBuffer m)
    {
        Fill(m, SKRectI.Create(0, 0, m.Width, m.Height), Sea);
        Fill(m, SKRectI.Create(97, 97, 1006, 606), SKColors.Black);
        Fill(m, SKRectI.Create(100, 100, 400, 600), A);
        Fill(m, SKRectI.Create(500, 100, 300, 300), B);
        Fill(m, SKRectI.Create(500, 400, 300, 300), E);
        Fill(m, SKRectI.Create(800, 100, 300, 600), C);
        Fill(m, SKRectI.Create(496, 100, 9, 600), SKColors.Black);   // A | B, A | E
        Fill(m, SKRectI.Create(796, 100, 9, 600), SKColors.Black);   // B | C, E | C
        Fill(m, SKRectI.Create(500, 396, 300, 9), SKColors.Black);   // B | E
    }

    public static int Engine()
    {
        fails = 0;
        var m = new TileBuffer(1200, 800);
        Draw(m);
        var px = (int x, int y) => PaintEngine.Sample(m, x, y);
        var piece = FloodFill.Find(m, 650, 250, 0, true, 0, true);
        var s = new TileEditSession(m);
        PaintEngine.FillMask(m, piece, A, 1, false, s);
        var old = Annex.FindOldBorder(m, piece, Annex.Argb(A), 0xFF000000u);
        PaintEngine.FillMask(m, old, A, 1, false, s);
        Check(px(650, 250) == A, "the piece takes the nation's colour");
        Check(px(500, 250) == A && px(496, 250) == A && px(504, 250) == A, "the old A | B border is gone across its whole width");
        Check(px(500, 120) == A && px(500, 380) == A, "...along its whole length, except at the junctions");
        Check(px(650, 400) == SKColors.Black && px(650, 397) == SKColors.Black && px(650, 404) == SKColors.Black, "B | E border stays (whole width)");
        Check(px(800, 250) == SKColors.Black && px(796, 250) == SKColors.Black && px(804, 250) == SKColors.Black, "B | C border stays");
        Check(px(500, 550) == SKColors.Black, "A | E border stays");
        Check(px(650, 98) == SKColors.Black && px(500, 98) == SKColors.Black && px(500, 97) == SKColors.Black, "the coast stays, also where the old border met it");
        Check(px(500, 400) == SKColors.Black, "the A / B / E junction stays");
        // a slice: a new red border cuts E in two; annex the left part to A, the red stays
        Fill(m, SKRectI.Create(650, 405, 5, 295), SKColors.Red);
        var slice = FloodFill.Find(m, 600, 550, 0, true, 0, true);
        var s2 = new TileEditSession(m);
        PaintEngine.FillMask(m, slice, A, 1, false, s2);
        var old2 = Annex.FindOldBorder(m, slice, Annex.Argb(A), 0xFFFF0000u);
        PaintEngine.FillMask(m, old2, A, 1, false, s2);
        Check(px(600, 550) == A && px(700, 550) == E, "slice annexed, the rest of E keeps its colour");
        Check(px(652, 550) == SKColors.Red, "the new red border stays");
        Check(px(500, 550) == A, "the old A | E border along the slice is gone");
        Console.WriteLine($"dbg {px(600,400)} {px(600,396)} {px(600,404)} {px(600,395)} {px(600,405)} {px(652,400)} {px(640,400)}");
        Check(px(600, 400) == A, "the border between the slice and B (annexed to A before) goes too");
        // a new border across two countries to the coast: the strip above it joins the winner in both
        {
            var mm = new TileBuffer(1000, 600);
            Fill(mm, SKRectI.Create(0, 0, 1000, 600), Sea);
            Fill(mm, SKRectI.Create(47, 47, 906, 506), SKColors.Black);
            Fill(mm, SKRectI.Create(50, 50, 900, 500), C);
            Fill(mm, SKRectI.Create(50, 50, 300, 500), A);    // winner
            Fill(mm, SKRectI.Create(650, 50, 300, 500), E);   // Y
            Fill(mm, SKRectI.Create(346, 50, 9, 500), SKColors.Black);
            Fill(mm, SKRectI.Create(646, 50, 9, 500), SKColors.Black);
            var sess = new TileEditSession(mm);
            var line = new SelectionMask(1000, 600);
            for (var y = 216; y <= 224; y++) { line.SetSpan(355, 645, y); line.SetSpan(655, 949, y); }
            PaintEngine.FillMask(mm, line, SKColors.Black, 1, false, sess);
            var (got, _) = Annex.FinishBrush(mm, line, A, SKColors.Black, true, sess);
            var q = (int x, int y) => PaintEngine.Sample(mm, x, y);
            Check(q(500, 120) == A && q(800, 120) == A, $"strip above the line joins in both countries ({q(500, 120)} {q(800, 120)})");
            Check(q(500, 400) == C && q(800, 400) == E, "below the line both keep their colour");
            Check(q(650, 120) == A && q(650, 400) == SKColors.Black, "their old border goes above the line only");
            // a line that cuts nothing off takes nothing
            var mm2 = new TileBuffer(1000, 600); Draw(mm2);
            var line2 = new SelectionMask(1000, 600);
            for (var y = 246; y <= 254; y++) line2.SetSpan(505, 600, y);
            PaintEngine.FillMask(mm2, line2, SKColors.Black, 1, false, new TileEditSession(mm2));
            var (got2, _) = Annex.FinishBrush(mm2, line2, A, SKColors.Black, true, new TileEditSession(mm2));
            Check(got2 == 0 && PaintEngine.Sample(mm2, 650, 300) == B, "a dangling line from the winner takes nothing");
            // a selection limits what is annexed
            var mm3 = new TileBuffer(1200, 800); Draw(mm3);
            var line3 = new SelectionMask(1200, 800);
            for (var y = 296; y <= 304; y++) line3.SetSpan(505, 795, y);
            PaintEngine.FillMask(mm3, line3, SKColors.Black, 1, false, new TileEditSession(mm3));
            var clip = new SelectionMask(1200, 800);
            for (var y = 0; y < 800; y++) clip.SetSpan(0, 600, y);
            Annex.FinishBrush(mm3, line3, A, SKColors.Black, true, new TileEditSession(mm3), 0, clip);
            Check(PaintEngine.Sample(mm3, 550, 200) == A && PaintEngine.Sample(mm3, 700, 200) == B, "only inside the selection");
        }
        // the user's case: a line from the winner across T, over the T | C border, through C and back to the winner;
        // the old T | C border between the two annexed pieces goes, junction included
        {
            var T = SKColor.Parse("#ABA194");
            var mm = new TileBuffer(1200, 800);
            Fill(mm, SKRectI.Create(0, 0, 1200, 800), T);
            Fill(mm, SKRectI.Create(0, 300, 600, 500), A);
            Fill(mm, SKRectI.Create(600, 300, 600, 500), C);
            Fill(mm, SKRectI.Create(0, 290, 1200, 19), SKColors.Black);   // 19 px borders like the user's
            Fill(mm, SKRectI.Create(591, 300, 19, 500), SKColors.Black);
            var sess = new TileEditSession(mm);
            var st = new Stroke(mm, new StrokeSettings(19, false, 1, true, false, SKColors.Black, false, null,
                Annex.BrushSkips(0xFF000000u, Annex.Argb(A))), sess, 400, 320);
            st.LineTo(400, 200); st.LineTo(750, 200); st.LineTo(750, 450); st.LineTo(560, 450);
            var (got, gone) = Annex.FinishBrush(mm, st.PaintedMask(), A, SKColors.Black, true, sess);
            var q = (int x, int y) => PaintEngine.Sample(mm, x, y);
            Check(q(550, 250) == A && q(680, 380) == A, $"both pieces annexed ({q(550, 250)} {q(680, 380)})");
            Check(q(680, 299) == A && q(700, 295) == A, $"old T | C border between the two pieces is gone ({q(680, 299)} {q(700, 295)})");
            Check(q(600, 299) == A && q(600, 330) == A, $"the old junction is gone ({q(600, 299)} {q(600, 330)})");
            Check(q(300, 299) == SKColors.Black && q(900, 299) == SKColors.Black && q(600, 600) == SKColors.Black, "borders outside the line stay");
            if (Environment.GetEnvironmentVariable("ANNEX_PNG") is { } dir)
            {
                using var bmp = new SKBitmap(1200, 800);
                for (var y = 0; y < 800; y++) for (var x = 0; x < 1200; x++) bmp.SetPixel(x, y, q(x, y));
                using var img = SKImage.FromBitmap(bmp);
                File.WriteAllBytes(Path.Combine(dir, "user_case.png"), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
            }
        }
        // speed: a big country with a long border (12000 x 6000 map, 9 px borders)
        var big = new TileBuffer(12000, 6000);
        Fill(big, SKRectI.Create(0, 0, 12000, 6000), Sea);
        Fill(big, SKRectI.Create(200, 200, 5800, 5600), A);
        Fill(big, SKRectI.Create(6000, 200, 5800, 5600), B);
        Fill(big, SKRectI.Create(5996, 200, 9, 5600), SKColors.Black);
        Fill(big, SKRectI.Create(6005, 3000, 5795, 9), SKColors.Black);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var bigPiece = FloodFill.Find(big, 9000, 1000, 0, true, 0, true);
        var bigOld = Annex.FindOldBorder(big, bigPiece, Annex.Argb(A), 0xFF000000u);
        Console.WriteLine($"     big annex: {bigPiece.CountPixels():N0} px, old border {bigOld.CountPixels():N0} px in {sw.ElapsedMilliseconds} ms");
        Check(bigOld.CountPixels() > 9 * 2700 && sw.ElapsedMilliseconds < 5000, "a big annex is quick enough");
        return fails;
    }

    /// <summary>Annexing a whole country removes its flag (one undo step); smart layer selection.</summary>
    public static int Whole()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "annexvm-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        AppSettings.Dir = root;
        var doc = new CanvasDocument(1200, 800) { Background = SKColors.White };
        var era = new LayerNode("1938", LayerRole.EraFolder, Avalonia.Media.Colors.Transparent);
        var map = new LayerNode("Political", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        Draw(map.Pixels);
        Fill(map.Pixels, SKRectI.Create(1100, 50, 60, 40), B); // an island of B elsewhere
        using var bmp = new SKBitmap(60, 40); bmp.Erase(SKColors.Red);
        using var img = SKImage.FromBitmap(bmp);
        var pic = new FlagPicture(img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        var flags = new LayerNode("Flags", LayerRole.Flags, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer(),
            PlacedFlags = [new PlacedFlag(pic) { Rect = SKRectI.Create(250, 400, 60, 40), NameEn = "Germany", Color = A },
                           new PlacedFlag(pic) { Rect = SKRectI.Create(620, 230, 60, 40), NameEn = "Austria" }] };
        era.Children.Add(flags);
        era.Children.Add(map);
        doc.Eras.Add(era);
        doc.Layer = map.Pixels;
        doc.RebuildStack();
        var file = Path.Combine(root, "t.midad");
        DocumentIO.SaveMidad(doc, file);
        var vm = new MainWindowViewModel();
        void Wait(Task t) { using var cts = new CancellationTokenSource(); t.ContinueWith(_ => cts.Cancel()); Avalonia.Threading.Dispatcher.UIThread.MainLoop(cts.Token); }
        void Settle() { for (var i = 0; i < 400; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); if (!vm.IsBusy && i > 5) break; } }
        Wait(vm.OpenAsync(file));
        var e = vm.EraLayers[0];
        var m = e.Children.First(c => c.Role == LayerRole.EraMap);
        var fl = e.Children.First(c => c.PlacedFlags != null);

        // smart layer selection: era selected, a map tool chosen = its map layer selected
        vm.SelectToolByKey("G");
        vm.SelectedLayer = e;
        vm.SelectToolByKey("F");
        Check(vm.SelectedLayer == m, $"Bucket chosen with the era selected: its map layer is selected ({vm.SelectedLayer?.Name})");
        vm.SelectedLayer = fl;
        vm.PatternIndex = 2;
        vm.SecondaryColor = Avalonia.Media.Color.FromArgb(255, A.Red, A.Green, A.Blue);
        vm.PrimaryColor = Avalonia.Media.Colors.Black;
        // a contiguous click leaves B's island: the flag stays
        var steps = vm.Document.History.Done.Count;
        vm.PointerDown(650, 300, true, KeyModifiers.None); vm.PointerUp(); Settle();
        Check(vm.SelectedLayer == m, "clicking with the bucket while the Flags layer is selected works on the map layer");
        Check(PaintEngine.Sample(m.Pixels!, 650, 300) == A && fl.PlacedFlags!.Count == 2, $"part of B annexed, an island of B is left: its flag stays ({fl.PlacedFlags!.Count})");
        vm.EnterPressed();
        vm.Document.History.Undo();
        // Shift+click: every area of B, the country is gone, so is its flag (Austria had no remembered colour: read under it)
        vm.PointerDown(650, 300, true, KeyModifiers.Shift); vm.PointerUp(); Settle();
        Check(PaintEngine.Sample(m.Pixels!, 1120, 70) == A, "Shift+click annexes the island too");
        Check(fl.PlacedFlags!.Count == 1 && fl.PlacedFlags[0].NameEn == "Germany", $"Austria's flag removed, Germany's stays ({string.Join(",", fl.PlacedFlags.Select(f => f.NameEn))})");
        Check(vm.Document.History.Done.Count == steps + 1 && vm.StatusMessage.Contains("Austria"), $"one undo step, status names the flag ({vm.StatusMessage})");
        vm.EnterPressed();
        vm.Document.History.Undo();
        Check(fl.PlacedFlags!.Count == 2 && PaintEngine.Sample(m.Pixels!, 650, 300) == B, "Ctrl+Z brings the country and its flag back");
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        var vm = new MainWindowViewModel();
        var layer = vm.Document.Layer;
        Draw(layer);
        vm.SelectToolByKey("F");
        vm.PatternIndex = 2;
        Check(vm.ShowAnnexOptions, "Annex shows its option for the bucket");
        vm.SecondaryColor = Avalonia.Media.Color.FromArgb(255, A.Red, A.Green, A.Blue);
        vm.PrimaryColor = Avalonia.Media.Colors.Black;
        void Settle()
        {
            for (var i = 0; i < 400; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); if (!vm.IsBusy && i > 5) break; }
        }
        var steps = vm.Document.History.Done.Count;
        vm.PointerDown(1000, 300, true, KeyModifiers.None); vm.PointerUp();
        Settle();
        Check(PaintEngine.Sample(layer, 1000, 300) == A && PaintEngine.Sample(layer, 800, 300) == SKColors.Black,
            "C annexed to A, but C never touched A, so its border with B stays");
        Check(vm.Document.History.Done.Count == steps + 1 && vm.Document.History.Last!.Name == "Annex", "one undo step named Annex");
        // left click (per the user): the Primary colour takes the land, Secondary is the border
        vm.EnterPressed(); vm.Document.History.Undo();
        (vm.PrimaryColor, vm.SecondaryColor) = (vm.SecondaryColor, vm.PrimaryColor);
        vm.PointerDown(1000, 300, false, KeyModifiers.None); vm.PointerUp();
        Settle();
        Check(PaintEngine.Sample(layer, 1000, 300) == A && vm.Document.History.Done.Count == steps + 1, "left click: annexed into the Primary colour");
        vm.EnterPressed(); vm.Document.History.Undo();
        (vm.PrimaryColor, vm.SecondaryColor) = (vm.SecondaryColor, vm.PrimaryColor);
        vm.PointerDown(1000, 300, true, KeyModifiers.None); vm.PointerUp();
        Settle();
        vm.AnnexDissolve = false;
        Settle();
        Check(vm.Document.History.Done.Count == steps + 1, "turning the option off redoes it live, still one step");
        vm.Document.History.Undo();
        Check(PaintEngine.Sample(layer, 1000, 300) == C, "Ctrl+Z gives C back");

        // Annex brush (per the user): draw the new border from the winner, across the land, back to the winner
        Draw(layer);
        vm.SelectToolByKey("B");
        vm.PatternIndex = 2;
        Check(vm.ShowAnnexOptions, "Annex brush shows Dissolve");
        vm.BrushSize = 9;
        vm.AnnexDissolve = true;
        steps = vm.Document.History.Done.Count;
        vm.PointerDown(450, 150, false, KeyModifiers.None);
        vm.PointerDrag(600, 150); vm.PointerDrag(600, 300); vm.PointerDrag(450, 300);
        vm.PointerUp();
        var px = (int x, int y) => PaintEngine.Sample(layer, x, y);
        Check(vm.Document.History.Done.Count == steps + 1 && vm.Document.History.Last!.Name == "Annex", "the stroke is one undo step named Annex");
        Check(px(550, 220) == A, $"the land cut off between A and the new border joins A ({px(550, 220)})");
        Check(px(500, 220) == A && px(497, 220) == A && px(503, 220) == A, $"old A | B border there dissolved ({px(500, 220)})");
        Check(px(600, 220) == SKColors.Black && px(596, 220) == SKColors.Black && px(604, 220) == SKColors.Black, "the new border is the brush size (9 px)");
        Check(px(650, 220) == B && px(550, 120) == B && px(550, 350) == B, "the rest of B stays B");
        Check(px(470, 150) == A && px(470, 300) == A, "no border drawn inside A where the stroke started and ended");
        Check(px(500, 120) == SKColors.Black && px(500, 360) == SKColors.Black, "the old border stays where B still meets A");
        // clean corners: where the dissolved border met the new one, no lump (A | B line ends at the new line)
        Check(px(500, 140) == SKColors.Black && px(500, 160) == A && px(493, 150) == A, $"corner at the new border's end is clean ({px(500, 140)} {px(500, 160)} {px(493, 150)})");

        // Magic Wand + Border-Lock (per the user): 100% tolerance selects the whole country inside its borders
        Draw(layer);
        layer.DrawRegion(SKRectI.Create(540, 200, 20, 20), cv => { using var p = new SKPaint { Color = SKColors.Empty, BlendMode = SKBlendMode.Src }; cv.DrawRect(540, 200, 20, 20, p); }); // uncoloured pixels inside B
        vm.SelectToolByKey("W");
        vm.BorderLock = true; vm.Tolerance = 100; vm.Contiguous = true; vm.GapJump = 0;
        vm.PointerDown(550, 210, false, KeyModifiers.None); vm.PointerUp();
        for (var i = 0; i < 300 && (vm.IsBusy || i < 5); i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var sel = vm.Selection;
        Check(sel != null && sel.Get(550, 210) && sel.Get(650, 220) && !sel.Get(500, 220) && !sel.Get(450, 220) && !sel.Get(20, 20),
            "wand + Border-Lock at 100%: the see-through hole and all of B, never its border, A or the sea");
        vm.EnterPressed(); vm.Document.History.Undo();
        vm.Tolerance = 0;
        vm.SelectToolByKey("B"); vm.PatternIndex = 2;
        Draw(layer);

        // tool keys (per the user): the same key again cycles the mode, each tool remembers its own
        vm.SelectToolByKey("K");
        vm.SelectToolByKey("B");
        var bp = vm.PatternIndex;
        vm.SelectToolByKey("B"); var b1 = vm.PatternIndex;
        vm.SelectToolByKey("B"); var b2 = vm.PatternIndex;
        vm.SelectToolByKey("F"); var f0 = vm.PatternIndex;
        vm.SelectToolByKey("K"); vm.SelectToolByKey("B"); var bBack = vm.PatternIndex;
        vm.SelectToolByKey("B"); var bWrap = vm.PatternIndex;
        Check(b1 == (bp + 1) % 3 && b2 == (bp + 2) % 3 && bBack == b2 && bWrap == bp && vm.SelectedTool.Kind == ToolKind.Brush,
            $"B again cycles Solid / Occupation / Annex, and the Brush remembers its mode ({bp} {b1} {b2} back {bBack} wrap {bWrap})");
        vm.SelectToolByKey("W"); vm.SelectToolByKey("W"); var w1 = vm.SelModeIndex;
        vm.SelectToolByKey("S"); var s0 = vm.SelModeIndex;
        vm.SelectToolByKey("W");
        Check(w1 == 1 && s0 == 0 && vm.SelModeIndex == 1, $"W again: Add; the Wand keeps its own mode after the Lasso ({w1} {s0} {vm.SelModeIndex})");
        vm.SelModeIndex = 0;
        vm.SelectToolByKey("B"); vm.PatternIndex = 2;

        // right click (per the user): the border in Secondary, the winner in Primary
        Draw(layer);
        (vm.PrimaryColor, vm.SecondaryColor) = (vm.SecondaryColor, vm.PrimaryColor);
        vm.PointerDown(450, 150, true, KeyModifiers.None);
        vm.PointerDrag(600, 150); vm.PointerDrag(600, 300); vm.PointerDrag(450, 300);
        vm.PointerUp();
        Check(px(550, 220) == A && px(600, 220) == SKColors.Black && px(650, 220) == B, $"right-drag: same annex with the colours swapped ({vm.StatusMessage})");
        (vm.PrimaryColor, vm.SecondaryColor) = (vm.SecondaryColor, vm.PrimaryColor);

        // Golan Heights: from the B | E border down to the coast; the part next to A joins it, the rest (only next to C) stays
        Draw(layer);
        vm.PointerDown(600, 395, false, KeyModifiers.None); vm.PointerDrag(600, 705); vm.PointerUp();
        Check(px(550, 550) == A, $"the cut-off part next to A joins A ({px(550, 550)})");
        Check(px(700, 550) == E, "the rest of E (not next to A) stays E");
        Check(px(500, 550) == A, "old A | E border there dissolved");
        Check(px(600, 550) == SKColors.Black, "new border kept");
        Check(px(550, 400) == SKColors.Black && px(550, 396) == SKColors.Black && px(550, 404) == SKColors.Black, "border with B stays, whole width");
        Check(px(500, 395) == SKColors.Black && px(500, 410) == A && px(495, 405) == A, $"T junction with B's border is clean ({px(500, 395)} {px(500, 410)} {px(495, 405)})");
        Check(px(500, 702) == SKColors.Black && px(500, 699) == A, $"coast clean where the old border met it ({px(500, 702)} {px(500, 699)})");

        // a border that cuts nothing off annexes nothing
        Draw(layer);
        vm.PointerDown(650, 200, false, KeyModifiers.None); vm.PointerDrag(700, 250); vm.PointerUp();
        Check(px(660, 220) == B && vm.StatusMessage.Contains("Nothing was cut off"), "a line that cuts nothing off annexes nothing");
        // EDGE CASES
        // 1. a border that stops a few pixels short of the coast is carried on to it
        Draw(layer);
        vm.PointerDown(450, 500, false, KeyModifiers.None); vm.PointerDrag(600, 500); vm.PointerDrag(600, 690); vm.PointerUp();
        Check(px(550, 600) == A && px(700, 600) == E, $"gap to the coast closed: the part is annexed ({px(550, 600)}, {vm.StatusMessage})");
        Check(px(600, 697) == SKColors.Black, "the new border reaches the coast");
        // 2. slightly uneven country colours (Tolerance, as the bucket's)
        Draw(layer);
        for (var y = 405; y < 700; y += 2) Fill(layer, SKRectI.Create(505, y, 291, 1), new SKColor(0xC9, 0x4B, 0x3C));
        vm.Tolerance = 10;
        vm.PointerDown(600, 395, false, KeyModifiers.None); vm.PointerDrag(600, 705); vm.PointerUp();
        Check(px(550, 550) == A && px(550, 551) == A, $"uneven colour: the whole part is annexed, not every other row ({px(550, 550)} {px(550, 551)})");
        Check(px(700, 550) != A, "the rest stays");
        vm.Tolerance = 0;
        // 3. wrong colours are refused with a hint, nothing changes
        Draw(layer);
        var before = vm.Document.History.Done.Count;
        vm.SecondaryColor = Avalonia.Media.Colors.Black;
        vm.PointerDown(450, 200, false, KeyModifiers.None); vm.PointerDrag(600, 200); vm.PointerUp();
        Check(vm.Document.History.Done.Count == before && px(550, 200) == B && vm.StatusMessage.Contains("Secondary"), $"Secondary = a border colour: refused ({vm.StatusMessage})");
        vm.SecondaryColor = Avalonia.Media.Color.FromArgb(255, A.Red, A.Green, A.Blue);
        vm.PrimaryColor = vm.SecondaryColor;
        vm.PointerDown(450, 200, false, KeyModifiers.None); vm.PointerDrag(600, 200); vm.PointerUp();
        Check(vm.Document.History.Done.Count == before && vm.StatusMessage.Contains("Primary"), "Primary = Secondary: refused");
        vm.PrimaryColor = Avalonia.Media.Colors.Black;
        // 4. bucket click on a border or the sea is refused
        vm.SelectToolByKey("F"); vm.PatternIndex = 2;
        vm.PointerDown(500, 250, true, KeyModifiers.None); vm.PointerUp();
        for (var i = 0; i < 100 && (vm.IsBusy || i < 5); i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Check(vm.Document.History.Done.Count == before && px(500, 250) == SKColors.Black && vm.StatusMessage.Contains("click inside"), $"bucket on a border: refused ({vm.StatusMessage})");
        vm.PointerDown(20, 20, true, KeyModifiers.None); vm.PointerUp();
        for (var i = 0; i < 100 && (vm.IsBusy || i < 5); i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Check(vm.Document.History.Done.Count == before && px(20, 20) == Sea, "bucket on the sea: refused");
        vm.SelectToolByKey("B"); vm.PatternIndex = 2;

        if (Environment.GetEnvironmentVariable("ANNEX_PNG") is { } outDir)
        {
            void Save(TileBuffer b, string name)
            {
                using var bmp = new SKBitmap(1200, 800);
                for (var y = 0; y < 800; y++) for (var x = 0; x < 1200; x++) bmp.SetPixel(x, y, PaintEngine.Sample(b, x, y));
                using var img = SKImage.FromBitmap(bmp);
                File.WriteAllBytes(Path.Combine(outDir, name), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
            }
            Draw(layer); Save(layer, "before.png");
            // bucket: B joins A; brush: winner to winner into C... and a Golan-style cut of E
            vm.SelectToolByKey("F"); vm.PatternIndex = 2;
            vm.PointerDown(650, 250, true, KeyModifiers.None); vm.PointerUp();
            for (var i = 0; i < 300 && (vm.IsBusy || i < 5); i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
            vm.SelectToolByKey("B"); vm.PatternIndex = 2; vm.BrushSize = 9;
            vm.PointerDown(600, 395, false, KeyModifiers.None); vm.PointerDrag(640, 520); vm.PointerDrag(610, 705); vm.PointerUp();
            vm.PointerDown(700, 150, false, KeyModifiers.None); vm.PointerDrag(900, 180); vm.PointerDrag(950, 300); vm.PointerDrag(700, 330); vm.PointerUp();
            Save(layer, "after.png");
        }
        return fails;
    }
}

/// <summary>Automatic curved state labels (Phase 4): land pieces, curve fitting, Label nations, fitting by hand.</summary>
static class StateLabelTests
{
    private static int fails;
    private static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }

    public static readonly SKColor Sea = SKColor.Parse("#34587C"), Chile = SKColor.Parse("#C84B3C"), Ottoman = SKColor.Parse("#4A6B4E"),
        France = SKColor.Parse("#5B7DB8"), Prussia = SKColor.Parse("#8E8E8E"), Lux = SKColor.Parse("#D4AF37"), Ussr = SKColor.Parse("#B03030");

    /// <summary>2400 x 1400: a long thin diagonal Chile, a crescent Ottoman Empire, round France, Prussia with an exclave
    /// (13% of its main land) and a speck, tiny Luxembourg, a big USSR; 3 px black borders.</summary>
    public static void Draw(TileBuffer m)
    {
        m.DrawRegion(SKRectI.Create(0, 0, m.Width, m.Height), cv =>
        {
            cv.Clear(Sea);
            using var p = new SKPaint { IsAntialias = false };
            using var border = new SKPaint { IsAntialias = false, Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 3 };
            void Shape(SKPath path, SKColor c) { p.Color = c; cv.DrawPath(path, p); cv.DrawPath(path, border); }
            var chile = new SKPath(); chile.MoveTo(100, 100); chile.LineTo(160, 90); chile.LineTo(420, 1250); chile.LineTo(360, 1270); chile.Close(); Shape(chile, Chile);
            var ot = new SKPath(); ot.MoveTo(600, 500); ot.QuadTo(1000, 100, 1400, 500); ot.LineTo(1400, 650); ot.QuadTo(1000, 300, 600, 650); ot.Close(); Shape(ot, Ottoman);
            var fr = new SKPath(); fr.AddCircle(800, 1000, 220); Shape(fr, France);
            var pr = new SKPath(); pr.AddRect(new SKRect(1100, 800, 1500, 1050)); Shape(pr, Prussia);
            var pr2 = new SKPath(); pr2.AddRect(new SKRect(1600, 820, 1760, 900)); Shape(pr2, Prussia);
            var pr3 = new SKPath(); pr3.AddRect(new SKRect(1550, 1100, 1565, 1110)); Shape(pr3, Prussia);
            var lx = new SKPath(); lx.AddRect(new SKRect(1050, 1150, 1080, 1170)); Shape(lx, Lux);
            var su = new SKPath(); su.MoveTo(1500, 80); su.LineTo(2350, 80); su.LineTo(2350, 700); su.LineTo(2000, 760); su.LineTo(1800, 500); su.LineTo(1550, 520); su.Close(); Shape(su, Ussr);
        });
    }

    /// <summary>Points along a label's curve (the quadratic through its middle handle).</summary>
    private static IEnumerable<SKPoint> Along(float[] c, int n = 24)
    {
        SKPoint a = new(c[0], c[1]), m = new(c[2], c[3]), b = new(c[4], c[5]);
        var ctrl = new SKPoint(2 * m.X - (a.X + b.X) / 2, 2 * m.Y - (a.Y + b.Y) / 2);
        for (var i = 0; i <= n; i++)
        {
            var t = i / (float)n;
            yield return new SKPoint((1 - t) * (1 - t) * a.X + 2 * (1 - t) * t * ctrl.X + t * t * b.X, (1 - t) * (1 - t) * a.Y + 2 * (1 - t) * t * ctrl.Y + t * t * b.Y);
        }
    }

    public static int Engine()
    {
        fails = 0;
        var m = new TileBuffer(2400, 1400);
        Draw(m);
        RenderLayer[] layers = [new RenderLayer(m, 255, SKBlendMode.SrcOver)];
        SKColor[] cols = [Chile, Ottoman, France, Prussia, Lux, Ussr];
        var masks = StateLabels.ColorMasks(layers, 2400, 1400, SKColors.Transparent, cols);
        var pieces = masks.Select(k => StateLabels.Components(k)).ToArray();
        Check(pieces[3].Count == 3, $"Prussia has 3 pieces ({pieces[3].Count})");
        Check(StateLabels.Significant(pieces[3], 0.15).Count == 1 && StateLabels.Significant(pieces[3], 0.10).Count == 2,
            "the exclave (13% of the main land) is labelled from 10%, not from 15%; the speck never");
        Check(pieces[5].Count == 1 && pieces[5][0].Area > 400_000, "USSR is one piece");
        foreach (var (y, x0, x1) in pieces[2][0].Runs.Take(50)) if (PaintEngine.Sample(m, x0, y) != France || PaintEngine.Sample(m, x1 - 1, y) != France) { Check(false, "runs hold only France's pixels"); break; }
        // diagonal touch: two squares meeting at one corner are two pieces (4-connected)
        var diag = new SelectionMask(100, 100);
        for (var y = 10; y < 20; y++) diag.SetSpan(10, 19, y);
        for (var y = 20; y < 30; y++) diag.SetSpan(20, 29, y);
        Check(StateLabels.Components(diag).Count == 2, "pieces touching only at a corner stay apart");
        // runs across tile edges
        var wide = new SelectionMask(1500, 10);
        wide.SetSpan(100, 1400, 5);
        var w1 = StateLabels.Components(wide);
        Check(w1.Count == 1 && w1[0].Runs.Count == 1 && w1[0].Area == 1301, $"a run across tiles is one run ({w1.Count}, {w1.FirstOrDefault()?.Runs.Count})");

        var style = LabelStyle.DefaultFor(LabelGroup.States);
        LabelFit? FitOf(int i, string name, IReadOnlyList<SKRectI>? obst = null) =>
            StateLabels.Fit(pieces[i][0], LabelRender.TextWidth(name, style), (float)style.Size, null, obst);
        foreach (var (i, name) in new[] { (0, "CHILE"), (1, "OTTOMAN EMPIRE"), (2, "FRANCE"), (3, "PRUSSIA"), (5, "SOVIET UNION") })
        {
            var f = FitOf(i, name);
            Check(f != null && f.FontPx >= 20, $"{name} gets a label ({f?.FontPx:F0} px)");
            if (f == null) continue;
            var piece = pieces[i][0];
            Check(Along(f.Curve).All(p => piece.Contains((int)p.X, (int)p.Y)), $"{name}: the whole curve lies on its land");
            // the text (fill 80%) is at most the curve's length; the clearance around it is land too
            var len = Along(f.Curve, 64).Zip(Along(f.Curve, 64).Skip(1), (a, b) => SKPoint.Distance(a, b)).Sum();
            var text = LabelRender.TextWidth(name, style) * f.Scale / 100;
            Check(text <= len * 0.81 + 1 && text >= len * 0.6, $"{name}: the text fills about 80% of the curve ({text:F0} of {len:F0})");
        }
        var ch = FitOf(0, "CHILE")!;
        Check(Math.Abs(ch.Curve[5] - ch.Curve[1]) > 2 * Math.Abs(ch.Curve[4] - ch.Curve[0]), "Chile's label runs along the country (steep)");
        Check(ch.Curve[3] > 450 && ch.Curve[3] < 900, $"...near its middle ({ch.Curve[3]:F0})");
        var fr = FitOf(2, "FRANCE")!;
        Check(Math.Abs(fr.Curve[5] - fr.Curve[1]) < 3 && Math.Abs(fr.Curve[3] - fr.Curve[1]) < 3, "round France gets a level, straight label");
        var ot = FitOf(1, "OTTOMAN EMPIRE")!;
        Check(ot.Curve[3] < ot.Curve[1] - 30, $"the crescent's label bows with it ({ot.Curve[1]:F0} {ot.Curve[3]:F0})");
        Check(Math.Abs(ot.Curve[0] + ot.Curve[4] - 2000) < 60, "...centred on it");
        Check(StateLabels.Fit(pieces[4][0], LabelRender.TextWidth("LUXEMBOURG", style), (float)style.Size) == null, "tiny Luxembourg is too small for a label");
        // a flag in the middle of France: the label moves off it
        var flag = SKRectI.Create(760, 970, 80, 60);
        var fr2 = FitOf(2, "FRANCE", [flag])!;
        var mid = new SKPoint(fr2.Curve[2], fr2.Curve[3]);
        Check(Along(fr2.Curve).All(p => !flag.Contains((int)p.X, (int)p.Y)) && Math.Abs(mid.Y - 1000) > 40, $"the label steers around a flag ({mid})");

        // speed: a 16000 x 8000 map with a big country
        var big = new TileBuffer(16000, 8000);
        big.DrawRegion(SKRectI.Create(0, 0, 16000, 8000), cv =>
        {
            cv.Clear(Sea);
            using var p = new SKPaint { IsAntialias = false, Color = Ussr };
            var path = new SKPath(); path.MoveTo(7000, 500); path.LineTo(15500, 600); path.LineTo(15000, 4000); path.LineTo(9000, 4500); path.LineTo(7200, 3000); path.Close();
            cv.DrawPath(path, p);
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var bm = StateLabels.ColorMasks([new RenderLayer(big, 255, SKBlendMode.SrcOver)], 16000, 8000, SKColors.Transparent, [Ussr, Chile]);
        var t1 = sw.ElapsedMilliseconds;
        var bp = StateLabels.Components(bm[0]);
        var t2 = sw.ElapsedMilliseconds;
        var bf = StateLabels.Fit(bp[0], LabelRender.TextWidth("SOVIET UNION", style), (float)style.Size);
        Console.WriteLine($"     16000 x 8000: masks {t1} ms, pieces {t2 - t1} ms, fit {sw.ElapsedMilliseconds - t2} ms, font {bf?.FontPx:F0} px");
        Check(bf != null && bf.FontPx > 300 && sw.ElapsedMilliseconds < 8000, "a 16K map's big country is labelled quickly and large");
        return fails;
    }

    public static int Tool()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "statelabels-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        AppSettings.Dir = root;
        var doc = new CanvasDocument(2400, 1400) { Background = SKColors.White };
        var era = new LayerNode("1939", LayerRole.EraFolder, Avalonia.Media.Colors.Transparent);
        var map = new LayerNode("Political", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        Draw(map.Pixels);
        using var bmp = new SKBitmap(60, 40); bmp.Erase(SKColors.Red);
        using var img = SKImage.FromBitmap(bmp);
        var pic = new FlagPicture(img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        PlacedFlag Flag(int cx, int cy, string en, string ar, SKColor? c) => new(pic) { Rect = SKRectI.Create(cx - 15, cy - 10, 30, 20), NameEn = en, NameAr = ar, Color = c };
        var flags = new LayerNode("Flags", LayerRole.Flags, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer(),
            PlacedFlags = [Flag(130, 250, "Chile", "تشيلي", Chile), Flag(1000, 330, "Ottoman Empire", "الدولة العثمانية", Ottoman),
                           Flag(700, 1000, "France", "فرنسا", France), Flag(1300, 850, "Prussia", "بروسيا", Prussia),
                           Flag(1065, 1160, "Luxembourg", "لوكسمبورغ", Lux), Flag(2200, 200, "Soviet Union", "الاتحاد السوفيتي", null)] };
        era.Children.Add(flags);
        era.Children.Add(map);
        doc.Eras.Add(era);
        doc.Layer = map.Pixels;
        doc.RebuildStack();
        var file = Path.Combine(root, "t.midad");
        DocumentIO.SaveMidad(doc, file);
        var vm = new MainWindowViewModel();
        void Wait(Task t) { using var cts = new CancellationTokenSource(); t.ContinueWith(_ => cts.Cancel()); Avalonia.Threading.Dispatcher.UIThread.MainLoop(cts.Token); }
        void Settle() { for (var i = 0; i < 400; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); if (!vm.IsBusy && i > 5) break; } }
        Wait(vm.OpenAsync(file));
        var e = vm.EraLayers[0];
        var steps = vm.Document.History.Done.Count;
        Wait(vm.LabelNationsCommand.ExecuteAsync(null));
        var labelsNode = e.Children.FirstOrDefault(c => c.Labels != null);
        Check(labelsNode != null && e.Children[0] == labelsNode, "Label nations makes a Labels layer at the top of the era");
        var labels = labelsNode?.Labels ?? [];
        string Names() => string.Join(", ", labels.Select(l => l.TextEn));
        Check(labels.Count == 5 && labels.All(l => l.IsCurved && l.Auto && l.Group == LabelGroup.States), $"5 curved labels: every nation but tiny Luxembourg ({Names()})");
        Check(labels.Any(l => l.TextEn == "Soviet Union" && l.TextAr == "الاتحاد السوفيتي"), "a flag without a colour learns it first; names in ENG and AR");
        Check(labels.First(l => l.TextEn == "France").Nation == "#5B7DB8", "labels remember their nation's colour");
        Check(vm.StatusMessage.Contains("Luxembourg") && vm.StatusMessage.Contains("too small"), $"status names the nation too small ({vm.StatusMessage})");
        Check(vm.Document.History.Done.Count == steps + 1, "one undo step");
        Check(labelsNode!.Pixels!.TileCount > 0, "the labels are drawn");
        // exclaves from 10%: Prussia's exclave gets its own label
        vm.ExclaveShare = 10;
        Wait(vm.LabelNationsCommand.ExecuteAsync(null));
        Check(labels.Count == 6 && labels.Count(l => l.TextEn == "Prussia") == 2, $"labelling again from 10%: the exclave too, nothing doubled ({Names()})");
        vm.UndoCommand.Execute(null);
        Check(labels.Count == 5, "Ctrl+Z brings the previous labels back");
        vm.RedoCommand.Execute(null);
        // a label moved by hand stays when labelling again
        vm.SelectToolByKey("T");
        var fr = labels.First(l => l.TextEn == "France");
        var id = fr.Id;
        vm.PointerDown(fr.Curve![2], fr.Curve[3], false, KeyModifiers.None);
        vm.PointerDrag(fr.Curve[2] + 5, fr.Curve[3] + 30);
        vm.PointerUp();
        Check(!fr.Auto, "a label dragged by hand is no longer automatic");
        Wait(vm.LabelNationsCommand.ExecuteAsync(null));
        Check(labels.Count(l => l.TextEn == "France") == 1 && labels.Any(l => l.Id == id), $"labelling again keeps it, and adds no second France ({Names()})");
        Check(vm.StatusMessage.Contains("by hand"), $"status says so ({vm.StatusMessage})");
        // remove a nation's labels (flag menu)
        var fl = e.Children.First(c => c.PlacedFlags != null);
        vm.RemoveNationLabels(new FlagRef(fl, fl.PlacedFlags!.First(f => f.NameEn == "Prussia")));
        Check(labels.All(l => l.TextEn != "Prussia"), "Remove its labels removes both of Prussia's labels");
        vm.UndoCommand.Execute(null);
        Check(labels.Count(l => l.TextEn == "Prussia") == 2, "...undoable");
        // label one nation only
        vm.RemoveNationLabels(new FlagRef(fl, fl.PlacedFlags!.First(f => f.NameEn == "Chile")));
        Wait(vm.LabelNation(new FlagRef(fl, fl.PlacedFlags!.First(f => f.NameEn == "Chile"))));
        Check(labels.Count(l => l.TextEn == "Chile") == 1 && labels.Count == 6, $"Label its land: only that nation ({Names()})");

        // by hand: wand the Ottoman land, Text tool, click inside it: fitted and named from its flag
        vm.RemoveNationLabels(new FlagRef(fl, fl.PlacedFlags!.First(f => f.NameEn == "Ottoman Empire")));
        vm.SelectToolByKey("W");
        vm.PointerDown(700, 520, false, KeyModifiers.None); vm.PointerUp(); Settle();
        vm.EnterPressed();
        Check(vm.HasSelection, "the wand selected the Ottoman land");
        vm.SelectToolByKey("T");
        steps = vm.Document.History.Done.Count;
        vm.PointerDown(1300, 480, false, KeyModifiers.None); vm.PointerUp();
        var hand = vm.SelectedLabel;
        Check(hand != null && hand.TextEn == "Ottoman Empire" && hand.TextAr == "الدولة العثمانية" && hand.IsCurved && hand.Nation == "#4A6B4E",
            $"a click inside the selection makes a fitted label named from the flag ({hand?.TextEn}, {hand?.IsCurved})");
        Check(hand != null && Math.Abs(hand.Curve![0] + hand.Curve[4] - 2000) < 80 && hand.Scale > 100, "...spanning the crescent, not where it was clicked");
        Check(vm.Document.History.Done.Count == steps + 1 && vm.Document.History.Last?.Name == "Add Label", "one Add Label step");
        // typing a longer name refits it
        var s0 = hand!.Scale;
        vm.LabelTextEn = "The Sublime Ottoman State";
        Check(hand.Scale < s0, $"typing a longer name refits the label smaller ({s0:F0} to {hand.Scale:F0})");
        // Fit with no selection: a label moved off-centre comes back
        vm.DeselectCommand.Execute(null);
        vm.EnterPressed();
        var ch = labels.First(l => l.TextEn == "Chile");
        vm.PointerDown(ch.Curve![2], ch.Curve[3], false, KeyModifiers.None);
        vm.PointerDrag(ch.Curve[2] + 2, ch.Curve[3] + 200);
        vm.PointerUp();
        var movedY = ch.Curve![3];
        Wait(vm.FitLabelCommand.ExecuteAsync(null));
        Check(Math.Abs(ch.Curve![3] - movedY) > 100 && Along(ch.Curve).All(p => PaintEngine.Sample(map.Pixels!, (int)p.X, (int)p.Y) == Chile), $"Fit puts a moved label back on its land ({movedY:F0} to {ch.Curve[3]:F0})");
        // saved and opened again: nation and automatic marks kept
        var file2 = Path.Combine(root, "t2.midad");
        Wait(vm.SaveAsync(file2));
        var vm2 = new MainWindowViewModel();
        Wait(vm2.OpenAsync(file2));
        var l2 = vm2.EraLayers[0].Children.First(c => c.Labels != null).Labels!;
        Check(l2.Count == labels.Count && l2.Any(l => l.Auto && l.Nation == "#8E8E8E") && l2.Any(l => !l.Auto && l.Nation == "#5B7DB8"), ".midad keeps each label's nation and automatic mark");
        return fails;
    }

    /// <summary>Name countries one by one: queue biggest first, fitted label per country, Enter / skip / exclaves / Esc.</summary>
    public static int Queue()
    {
        fails = 0;
        var root = Path.Combine(Path.GetTempPath(), "namequeue-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        AppSettings.Dir = root;
        var doc = new CanvasDocument(2400, 1400) { Background = SKColors.White };
        var era = new LayerNode("1939", LayerRole.EraFolder, Avalonia.Media.Colors.Transparent);
        var map = new LayerNode("Political", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        Draw(map.Pixels);
        using var bmp = new SKBitmap(60, 40); bmp.Erase(SKColors.Red);
        using var img = SKImage.FromBitmap(bmp);
        var pic = new FlagPicture(img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        var flags = new LayerNode("Flags", LayerRole.Flags, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer(),
            PlacedFlags = [new PlacedFlag(pic) { Rect = SKRectI.Create(685, 990, 30, 20), NameEn = "France", NameAr = "فرنسا", Color = France }] };
        era.Children.Add(flags);
        era.Children.Add(map);
        doc.Eras.Add(era);
        doc.Layer = map.Pixels;
        doc.RebuildStack();
        var file = Path.Combine(root, "q.midad");
        DocumentIO.SaveMidad(doc, file);
        var vm = new MainWindowViewModel();
        void Wait(Task t) { using var cts = new CancellationTokenSource(); t.ContinueWith(_ => cts.Cancel()); Avalonia.Threading.Dispatcher.UIThread.MainLoop(cts.Token); }
        Wait(vm.OpenAsync(file));
        vm.ExclaveShare = 10;
        var flies = new List<SKRect>();
        vm.FlyToRequested += r => flies.Add(r);
        Wait(vm.NameCountriesCommand.ExecuteAsync(null));
        Check(vm.IsNaming && vm.NamingText == "Country 1 of 5", $"5 countries queued, tiny Luxembourg left out ({vm.NamingText})");
        Check(vm.SelectedTool.Kind == ToolKind.Text && vm.HasSelection, "the Text tool is chosen and the country is selected");
        var l1 = vm.SelectedLabel;
        Check(l1 != null && l1.IsCurved && l1.TextEn == "" && l1.Curve![0] > 1500, "the biggest (USSR) comes first, with a fitted empty label");
        Check(flies.Count == 1 && flies[0].Left >= 1490 && flies[0].Right <= 2360, $"the view glides to it ({(flies.Count > 0 ? flies[0] : default)})");
        vm.LabelTextEn = "Soviet Union";
        vm.LabelTextAr = "الاتحاد السوفيتي";
        vm.EnterPressed();
        var all = vm.EraLayers[0].Children.First(c => c.Labels != null).Labels!;
        var labels = all; // named ones: Named()
        int Named() => all.Count(l => l.TextEn.Length > 0);
        Check(all.Any(l => l.TextEn == "Soviet Union" && l.Nation == "#B03030"), "Enter keeps the named label");
        Check(vm.NamingText == "Country 2 of 5" && vm.SelectedLabel?.TextEn == "France", $"next: France, named from its flag ({vm.SelectedLabel?.TextEn})");
        vm.EnterPressed();
        Check(Named() == 2 && vm.NamingText == "Country 3 of 5", "Enter on a flag-named country keeps it too");
        vm.EnterPressed(); // Ottoman Empire: no name, skipped
        Check(Named() == 2 && all.Count == 3 && vm.NamingText == "Country 4 of 5", $"Enter with no name skips (no empty label left) ({all.Count})");
        vm.LabelTextEn = "Prussia";
        vm.EnterPressed();
        Check(labels.Count(l => l.TextEn == "Prussia") == 2, "the exclave gets the same name");
        Check(vm.NamingText == "Country 5 of 5", "...and Chile is next");
        vm.CancelPending();
        Check(!vm.IsNaming && !vm.HasSelection && labels.Count == 4, $"Esc stops: no selection left, names kept ({labels.Count})");
        // the named ones are not asked again
        Wait(vm.NameCountriesCommand.ExecuteAsync(null));
        Check(vm.IsNaming && vm.NamingText == "Country 1 of 2", $"naming again asks only the unnamed ones ({vm.NamingText})");
        vm.SelectToolByKey("B");
        Check(!vm.IsNaming, "choosing another tool stops it");
        return fails;
    }

    public static readonly SKColor Denmark = SKColor.Parse("#C8102E"), Germany = SKColor.Parse("#7A7A7A"), Poland = SKColor.Parse("#D9A0A8"),
        Lake = SKColor.Parse("#496E85"), Line = SKColor.Parse("#7B343D");

    /// <summary>1800 x 900: Denmark in two big pieces 70 px of sea apart with a small island between, plus a small piece far out; Germany and East Prussia with Poland between
    /// them; five lakes inside Germany; a 3 px coloured line across Poland and Germany.</summary>
    public static void DrawWater(TileBuffer m)
    {
        m.DrawRegion(SKRectI.Create(0, 0, m.Width, m.Height), cv =>
        {
            cv.Clear(Sea);
            using var p = new SKPaint { IsAntialias = false };
            using var border = new SKPaint { IsAntialias = false, Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
            void Box(SKRect r, SKColor c) { p.Color = c; cv.DrawRect(r, p); cv.DrawRect(r, border); }
            Box(new SKRect(150, 150, 450, 450), Denmark);
            Box(new SKRect(520, 240, 640, 360), Denmark);
            Box(new SKRect(478, 290, 498, 310), Denmark); // Funen: a small island in the strait
            Box(new SKRect(150, 560, 210, 610), Denmark); // a small piece far out at sea
            Box(new SKRect(850, 250, 1300, 600), Germany);
            Box(new SKRect(1300, 250, 1420, 600), Poland);
            Box(new SKRect(1420, 300, 1600, 480), Germany);
            p.Color = Lake;
            foreach (var (x, y) in new[] { (900, 300), (1000, 520), (1150, 300), (1200, 500), (950, 420) }) cv.DrawRect(SKRect.Create(x, y, 30, 22), p);
            p.Color = Line;
            cv.DrawRect(new SKRect(860, 380, 1410, 383), p);
        });
    }

    public static int Water()
    {
        fails = 0;
        var m = new TileBuffer(1800, 900);
        DrawWater(m);
        RenderLayer[] layers = [new RenderLayer(m, 255, SKBlendMode.SrcOver)];
        SKColor[] cols = [Denmark, Germany, Poland, Lake, Line];
        var masks = StateLabels.ColorMasks(layers, 1800, 900, SKColors.Transparent, cols);
        var land = SelectionMask.Combine(SelectionMask.Combine(masks[0], masks[1], SelectionMode.Add), masks[2], SelectionMode.Add);
        Func<int, int, bool> OtherThan(int i) => (x, y) => land.Get(x, y) && !masks[i].Get(x, y);
        var dkAll = StateLabels.Components(masks[0], 2);
        var dk = StateLabels.Significant(dkAll, 0.15);
        var dkGroups = StateLabels.JoinAcrossWater(dk, OtherThan(0), dkAll);
        Check(dk.Count == 2 && dkGroups.Count == 1 && dkGroups[0].Bridge >= 20, $"Denmark's two pieces, 70 px of sea apart with an island between, get one label ({dk.Count} pieces, {dkGroups.Count} groups, bridge {dkGroups.FirstOrDefault()?.Bridge})");
        var style = LabelStyle.DefaultFor(LabelGroup.States);
        var g = dkGroups[0];
        var fit = StateLabels.Fit(g.Region, LabelRender.TextWidth("DENMARK", style), (float)style.Size, g.Options(new FitOptions(), OtherThan(0)));
        var alone = StateLabels.Fit(dk[0], LabelRender.TextWidth("DENMARK", style), (float)style.Size);
        Check(fit != null && Math.Min(fit.Curve[0], fit.Curve[4]) < 450 && Math.Max(fit.Curve[0], fit.Curve[4]) > 520,
            $"...spanning the strait ({(fit == null ? "none" : $"{fit.Curve[0]:F0} to {fit.Curve[4]:F0}")})");
        Check(fit != null && alone != null && fit.FontPx > alone.FontPx, $"...larger than on Jutland alone ({fit?.FontPx:F0} vs {alone?.FontPx:F0} px)");
        var de = StateLabels.Significant(StateLabels.Components(masks[1], 2), 0.15);
        Check(de.Count >= 2 && StateLabels.JoinAcrossWater(de, OtherThan(1)).Count == de.Count, "Germany and East Prussia (Poland between) stay apart");
        Check(!dkGroups[0].Region.Contains(170, 590), "...but not the small piece far out at sea");
        var noIsland = StateLabels.JoinAcrossWater(dk, OtherThan(0));
        Check(noIsland.Count == 2, "without the island to step on, 70 px is too far");
        Check(StateLabels.Components(masks[4], 2)[0].Thickness < 6 && dk[0].Thickness > 50, "a coloured line is thin, a country is not");

        // the naming run: no lake, no line; Denmark is one country across the water
        var root = Path.Combine(Path.GetTempPath(), "water-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        AppSettings.Dir = root;
        var doc = new CanvasDocument(1800, 900) { Background = SKColors.White };
        var era = new LayerNode("1939", LayerRole.EraFolder, Avalonia.Media.Colors.Transparent);
        var map = new LayerNode("Political", LayerRole.EraMap, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer() };
        DrawWater(map.Pixels);
        era.Children.Add(map);
        doc.Eras.Add(era);
        doc.Layer = map.Pixels;
        doc.RebuildStack();
        var file = Path.Combine(root, "w.midad");
        DocumentIO.SaveMidad(doc, file);
        var vm = new MainWindowViewModel();
        void Wait(Task t) { using var cts = new CancellationTokenSource(); t.ContinueWith(_ => cts.Cancel()); Avalonia.Threading.Dispatcher.UIThread.MainLoop(cts.Token); }
        Wait(vm.OpenAsync(file));
        Wait(vm.NameCountriesCommand.ExecuteAsync(null));
        Check(vm.IsNaming && vm.NamingText == "Country 1 of 3", $"3 countries queued: Germany, Denmark, Poland; no lake, no line ({vm.NamingText})");
        Check(!vm.ShowFont && !vm.ShowTextPath && !vm.ShowLabelExtras && vm.HasSelectedLabel, "naming shows only the name boxes, Skip and Stop");
        vm.NamingFullBar = true;
        Check(vm.ShowFont && vm.ShowOutline && vm.ShowLabelExtras, "Full bar brings every option back");
        vm.NamingFullBar = false;
        vm.LabelTextEn = "Germany";
        vm.EnterPressed();
        var dl = vm.SelectedLabel;
        Check(dl != null && Math.Min(dl.Curve![0], dl.Curve[4]) < 450 && Math.Max(dl.Curve[0], dl.Curve[4]) > 520, $"Denmark's label spans both pieces ({dl?.Curve?[0]:F0} to {dl?.Curve?[4]:F0})");
        // stretching a label by its end handle makes its text bigger
        vm.LabelTextEn = "Denmark";
        var l = vm.SelectedLabel!;
        var (ex, ey) = l.Curve![4] > l.Curve[0] ? (l.Curve[4], l.Curve[5]) : (l.Curve[0], l.Curve[1]);
        var scale0 = l.Scale;
        vm.PointerDown(ex, ey, false, KeyModifiers.None);
        vm.PointerDrag(ex + 120, ey);
        vm.PointerUp();
        Check(l.Scale > scale0 * 1.1, $"dragging a handle further out grows the text ({scale0:F0} to {l.Scale:F0} %)");
        vm.EnterPressed();
        Check(vm.NamingText == "Country 3 of 3", "Poland is next");
        vm.NotACountryCommand.Execute(null);
        Check(!vm.IsNaming && vm.Document.Settings.NotCountries?.Contains("#D9A0A8") == true, "Not a country remembers the colour and moves on (the run ends)");
        Wait(vm.NameCountriesCommand.ExecuteAsync(null));
        Check(!vm.IsNaming, "...and it is never asked again");
        return fails;
    }
}
