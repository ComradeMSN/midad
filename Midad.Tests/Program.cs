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
var fails = FlagTests.Engine() + FlagTests.Tool();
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
        var latin = TextShaper.Shape("Egypt", TextShaper.Typeface("DejaVu Sans", true, false, false), 40, spacing: 5);
        var latin0 = TextShaper.Shape("Egypt", TextShaper.Typeface("DejaVu Sans", true, false, false), 40);
        Check(Math.Abs(latin.Width - latin0.Width - 20) < 0.01, "letter spacing adds space between letters only");

        // Frame and name (per the user): drawn with the flag, name above it in the chosen language
        var nf = new PlacedFlag(pic) { Rect = SKRectI.Create(1000, 400, 120, 60), NameEn = "Egypt", NameAr = "مصر" };
        var nb = new TileBuffer(4000, 2000);
        var look = new FlagLook(Frame: 2, Names: true, NameSize: 40, Font: "DejaVu Sans");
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
        vm.SelectToolByKey("G");
        vm.ShowFlags();
        Check(vm.FlagCards.Count == 1, $"library shows the flag ({vm.FlagCards.Count})");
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
        Check(vm.Document.Settings.FlagFrame == 3 && vm.Document.History.Last!.Name == "Flag Frame", "frame width is an undo step saved in the map");
        vm.FlagFrame = 4;
        var fc2 = vm.Document.History.Done.Count;
        vm.UndoCommand.Execute(null);
        Check(vm.FlagFrame == 1 && vm.Document.History.Done.Count == fc2 - 1, "quick frame clicks are one step; undo restores 1 px");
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
