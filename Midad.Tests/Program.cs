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
var fails = FlagTests.Engine() + FlagTests.Tool() + LabelTests.Engine() + LabelTests.Tool();
Console.WriteLine(fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
return fails;

/// <summary>Placed flags (Phase 3): picture scaling, tiles, undo, .midad round trip, and the Flag tool itself.</summary>
static class FlagTests
{
    private static int fails;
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
        LayerNode FlagNode(string name, SKRectI at)
        {
            var pf = new PlacedFlag(pic) { Rect = at, Source = "Egypt/Egypt_1922.png", NameEn = "Egypt", NameAr = "مصر", Year = 1922 };
            var n = new LayerNode(name, LayerRole.Flags, Avalonia.Media.Colors.Transparent, era) { Pixels = doc.NewBuffer(), Flag = pf };
            FlagRender.Render(n.Pixels, pf);
            return n;
        }
        var f1 = FlagNode("Egypt flag 1922", SKRectI.Create(200, 200, 60, 30));
        var f2 = FlagNode("Egypt flag 1922 b", SKRectI.Create(700, 600, 120, 60));
        era.Children.Add(f1); era.Children.Add(f2); era.Children.Add(map);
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
        var bf = back.AllNodes().Where(n => n.Flag != null).ToList();
        Check(bf.Count == 2, "both flags come back as flags");
        Check(bf[0].Flag!.Rect == f1.Flag!.Rect && bf[1].Flag!.Rect == f2.Flag!.Rect, "flag boxes kept");
        Check(bf[0].Flag!.Picture.Png.AsSpan().SequenceEqual(png) && ReferenceEquals(bf[0].Flag!.Picture, bf[1].Flag!.Picture), "picture kept, shared");
        Check(bf[0].Flag!.NameAr == "مصر" && bf[0].Flag!.Year == 1922 && bf[0].Flag!.Source == "Egypt/Egypt_1922.png", "names, year and source kept");
        Check(bf[0].Role == LayerRole.Flags && bf[0].Parent?.Name == "1945", "flag layer stays in its era");
        Check(Px(bf[1].Pixels!, 701, 601).Red > 240, "flag pixels saved");
        Check(back.Settings.FlagHeight == 60, "flag height remembered in the map");
        // moving after load still works from the picture
        bf[1].Flag!.Rect = SKRectI.Create(10, 10, 240, 120);
        FlagRender.Render(bf[1].Pixels!, bf[1].Flag!);
        Check(Px(bf[1].Pixels!, 12, 12).Red > 240 && Px(bf[1].Pixels!, 701, 601).Alpha == 0, "a loaded flag can be moved and resized");

        // Clone Era copies flags as their own objects
        var copy = era.Clone(null);
        var cf = copy.Children.First(c => c.Flag != null);
        Check(cf.Flag != null && cf.Flag != f1.Flag && cf.Flag!.Rect == f1.Flag!.Rect && cf.Flag.Picture == f1.Flag.Picture, "Clone Era copies placed flags");
        cf.Flag!.Rect = SKRectI.Create(0, 0, 60, 30);
        Check(f1.Flag.Rect == SKRectI.Create(200, 200, 60, 30), "moving the copy leaves the original");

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
        var n = vm.SelectedLayer!;
        Check(n.Flag != null && n.Role == LayerRole.Flags, "placed flag is the selected Flags layer");
        Check(n.Parent == vm.ActiveEra && vm.ActiveEra!.Children[0] == n, "it sits at the top of the active era");
        Check(n.Flag!.Rect == SKRectI.Create(1025, 1000, 150, 100), $"centred where clicked, then dragged, 3:2 kept: {n.Flag.Rect}");
        Check(vm.Document.History.Done.Count == steps0 + 1 && vm.Document.History.Last!.Name == "Place Flag", "placing (and dragging) is one undo step");
        Check(vm.Overlay?.Frame != null, "handles shown");
        vm.EnterPressed();
        Check(vm.Overlay?.Frame == null && vm.SelectedLayer == n, "Enter lets go of the flag");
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
        var n2 = vm.SelectedLayer!;
        Check(n2 != n && n2.Flag!.Rect.Height == 200, "a new flag is as tall as the previous one");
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
        Check(!vm.Document.AllNodes().Contains(n2), "Delete removes the selected flag");
        vm.UndoCommand.Execute(null);
        Check(vm.Document.AllNodes().Contains(n2), "undo brings it back");
        // brush refused on a flag layer
        vm.SelectedLayer = n2;
        vm.SelectToolByKey("B");
        Check(vm.ColorsExpanded, "colours come back after the Flag tool");
        vm.PointerDown(3000, 3000, false, KeyModifiers.None); vm.PointerUp();
        Check(vm.StatusMessage.Contains("placed flag"), $"painting a flag layer is refused: {vm.StatusMessage}");
        Check(vm.Overlay?.Frame == null, "handles hidden with another tool");
        // drag from the library and drop on the map
        vm.SelectToolByKey("G");
        var lc = vm.Document.History.Done.Count;
        vm.LibraryDragOver(vm.FlagCards[0].Entry, 5000, 2000, true);
        Check(vm.Overlay?.Preview != null, "dragging a library flag over the map previews it");
        vm.LibraryDragOver(vm.FlagCards[0].Entry, 0, 0, false);
        Check(vm.Overlay?.Preview == null, "preview leaves when the pointer leaves the map");
        vm.LibraryDrop(vm.FlagCards[0].Entry, 5000, 2000, true);
        var dropped = vm.SelectedLayer!;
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
        Check(vm.StatusMessage.Contains("labels"), $"brush refused on the Labels layer: {vm.StatusMessage}");
        Directory.Delete(AppSettings.Dir, true);
        return fails;
    }
}
