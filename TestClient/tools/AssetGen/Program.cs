using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using SkiaSharp;
using Svg.Skia;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string root = FindRoot(AppContext.BaseDirectory);
string source = Path.Combine(root, "Assets", "svg");
string output = Path.Combine(root, "Textures");
// 수백 개의 변형·프레임은 리뷰 가능한 제작 원본 묶음에서 기계적으로 전개한다.
if (args.Contains("--materialize"))
{
    using var pack = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Assets", "asset-pack.json")));
    foreach (var entry in pack.RootElement.GetProperty("files").EnumerateArray())
    {
        string relative = entry[0].GetString()!;
        string file = Path.GetFullPath(Path.Combine(source, relative));
        if (!file.StartsWith(Path.GetFullPath(source) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || (Path.GetExtension(file) != ".svg" && Path.GetFileName(file) != "sheet.json"))
            throw new InvalidDataException("제작 원본 경로가 SVG 디렉터리를 벗어났다.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string content = entry[1].GetString()!;
        if (!File.Exists(file) || File.ReadAllText(file) != content) File.WriteAllText(file, content);
    }
}
Directory.CreateDirectory(output);
if (args.Contains("--wardrobe") || args.Contains("--materialize")) WardrobeAssets.Materialize(root);
var assets = new List<Asset>();
int failures = 0;
foreach (string file in Directory.GetFiles(source, "*.svg").Order())
{
    try
    {
        using var bitmap = Render(file);
        string key = Path.GetFileNameWithoutExtension(file);
        Save(bitmap, Path.Combine(output, key + ".png"));
        assets.Add(new(key, bitmap.Width, bitmap.Height, 1, 0));
    }
    catch (Exception ex) { Console.Error.WriteLine($"[실패] {file}: {ex.Message}"); failures++; }
}
string sheets = Path.Combine(source, "sheets");
if (Directory.Exists(sheets))
foreach (string directory in Directory.GetDirectories(sheets).Order())
{
    try
    {
        string key = Path.GetFileName(directory);
        if (assets.Any(a => a.Key == key)) throw new InvalidDataException("중복 텍스처 키다.");
        string[] frames = Directory.GetFiles(directory, "*.svg").Order().ToArray();
        if (frames.Length is < 1 or > 99) throw new InvalidDataException("프레임 수는 1~99여야 한다.");
        for (int i = 0; i < frames.Length; i++)
            if (Path.GetFileName(frames[i]) != $"{i + 1:00}.svg") throw new InvalidDataException("01.svg부터 연속 번호여야 한다.");
        using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "sheet.json")));
        int fps = settings.RootElement.GetProperty("fps").GetInt32();
        if (fps is < 1 or > 60) throw new InvalidDataException("fps는 1~60이어야 한다.");
        using var first = Render(frames[0]);
        if (first.Width * frames.Length > 16384) throw new InvalidDataException("GPU 시트 폭 제한 초과다.");
        using var atlas = new SKBitmap(new SKImageInfo(first.Width * frames.Length, first.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        using (var canvas = new SKCanvas(atlas))
        {
            canvas.Clear(SKColors.Transparent);
            for (int i = 0; i < frames.Length; i++)
            {
                using var frame = Render(frames[i]);
                if (frame.Width != first.Width || frame.Height != first.Height) throw new InvalidDataException($"프레임 크기 불일치: {frames[i]}");
                canvas.DrawBitmap(frame, i * first.Width, 0, SKSamplingOptions.Default);
            }
        }
        Save(atlas, Path.Combine(output, key + ".png"));
        File.WriteAllText(Path.Combine(output, key + ".json"), JsonSerializer.Serialize(new
        { frameWidth = first.Width, frameHeight = first.Height, frameCount = frames.Length, fps }));
        assets.Add(new(key, first.Width, first.Height, frames.Length, fps));
    }
    catch (Exception ex) { Console.Error.WriteLine($"[실패] {directory}: {ex.Message}"); failures++; }
}
if (failures > 0) return 1;
if (args.Contains("--preview")) Preview(output, assets);
Gallery(root, assets);
Console.WriteLine($"완료: 단일 {assets.Count(a => a.Fps == 0)}, 시트 {assets.Count(a => a.Fps > 0)}, 프레임 {assets.Where(a => a.Fps > 0).Sum(a => a.Frames)}, 실패 {failures}");
return 0;

static SKBitmap Render(string file)
{
    var node = XDocument.Load(file).Root ?? throw new InvalidDataException("SVG 루트가 없다.");
    int w = int.Parse(node.Attribute("width")?.Value ?? "0"), h = int.Parse(node.Attribute("height")?.Value ?? "0");
    if (w is < 1 or > 4096 || h is < 1 or > 4096 || node.Attribute("viewBox")?.Value != $"0 0 {w} {h}")
        throw new InvalidDataException("width/height/viewBox 계약 위반이다.");
    using var svg = new SKSvg();
    var picture = svg.Load(file) ?? throw new InvalidDataException("SVG를 읽을 수 없다.");
    var b = picture.CullRect;
    if (b.Left < 0 || b.Top < 0 || b.Right > w || b.Bottom > h) Console.Error.WriteLine($"[경고] 캔버스 초과 {file}: {b}");
    var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
    using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.Transparent); canvas.DrawPicture(picture); }
    if (!bitmap.Pixels.Any(p => p.Alpha > 0)) { bitmap.Dispose(); throw new InvalidDataException("빈 그림이다."); }
    return bitmap;
}
static void Save(SKBitmap bitmap, string file)
{
    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using var stream = File.Create(file);
    data.SaveTo(stream);
}
static void Preview(string output, List<Asset> assets)
{
    using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(228, 215, 181) };
    using var font = new SKFont(SKTypeface.Default, 11);
    var ordered = assets.OrderBy(a => a.Key).ToArray();
    for (int page = 0; page * 60 < ordered.Length; page++)
    {
        using var bitmap = new SKBitmap(1200, 1080);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(27, 34, 40));
        for (int i = 0; i < 60 && page * 60 + i < ordered.Length; i++)
        {
            var a = ordered[page * 60 + i];
            using var src = SKBitmap.Decode(Path.Combine(output, a.Key + ".png"));
            int x = i % 10 * 120, y = i / 10 * 180;
            float scale = Math.Min(112f / a.Width, 140f / a.Height);
            canvas.DrawBitmap(src, new SKRect(0, 0, a.Width, a.Height), SKRect.Create(x + (120 - a.Width * scale) / 2, y + 4, a.Width * scale, a.Height * scale), SKSamplingOptions.Default);
            canvas.DrawText(a.Key[..Math.Min(19, a.Key.Length)], x + 3, y + 156, SKTextAlign.Left, font, paint);
            if (a.Key.Length > 19) canvas.DrawText(a.Key[19..], x + 3, y + 170, SKTextAlign.Left, font, paint);
        }
        Save(bitmap, Path.Combine(output, $"_catalog_{page + 1:00}.png"));
    }
    using var check = new SKBitmap(1200, 760);
    using (var canvas = new SKCanvas(check))
    {
        canvas.Clear(new SKColor(27, 34, 40));
        foreach (string key in new[] { "body_male", "tunic_male", "bottom_1", "top_1", "shield_1", "weapon_1", "hat_1" })
        {
            using var src = SKBitmap.Decode(Path.Combine(output, key + ".png"));
            canvas.DrawBitmap(src, 0, 0, SKSamplingOptions.Default);
        }
        using var line = new SKPaint { Color = SKColors.Cyan, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
        foreach (var r in new[] { new SKRect(0,0,200,86), new SKRect(0,86,66,320), new SKRect(134,86,200,320), new SKRect(66,86,134,196), new SKRect(66,196,100,320), new SKRect(100,196,134,320) }) canvas.DrawRect(r, line);
        foreach (var p in new[] { new SKPoint(100,86), new SKPoint(51,100), new SKPoint(149,100), new SKPoint(100,196), new SKPoint(85,198), new SKPoint(115,198) }) canvas.DrawCircle(p, 3, line);
        var tiles = assets.Where(a => a.Key.StartsWith("tile_") && !a.Key.Contains("shore") && !a.Key.Contains("rail") && !a.Key.Contains("edge")).Take(10).ToArray();
        for (int i = 0; i < tiles.Length; i++)
        {
            using var tile = SKBitmap.Decode(Path.Combine(output, tiles[i].Key + ".png"));
            int ox = 210 + i % 5 * 195, oy = i / 5 * 220;
            for (int y = 0; y < 3; y++) for (int x = 0; x < 3; x++) canvas.DrawBitmap(tile, new SKRect(0,0,64,64), SKRect.Create(ox+x*64,oy+y*64,64,64), SKSamplingOptions.Default);
            canvas.DrawText(tiles[i].Key, ox, oy+205, SKTextAlign.Left, font, paint);
        }
        int offset = 0;
        foreach (string key in new[] { "obj_house_1", "obj_tree_1", "obj_well", "obj_cave_entrance" })
        {
            string file = Path.Combine(output, key + ".png");
            if (!File.Exists(file)) continue;
            using var obj = SKBitmap.Decode(file);
            for (int y = 0; y < obj.Height; y += 64) for (int x = 0; x < obj.Width; x += 64) canvas.DrawRect(SKRect.Create(offset+x,470+y,64,64),line);
            canvas.DrawBitmap(obj, offset, 470, SKSamplingOptions.Default); offset += obj.Width + 20;
        }
    }
    Save(check, Path.Combine(output, "_preview.png"));
}
static void Gallery(string root, List<Asset> assets)
{
    string template = File.ReadAllText(Path.Combine(root, "tools", "AssetGen", "gallery-template.html"));
    string repositoryRoot = Directory.GetParent(root)!.FullName;
    File.WriteAllText(Path.Combine(repositoryRoot, "gallery.html"), template.Replace("/*ASSETS*/[]", JsonSerializer.Serialize(assets)));
}
static string FindRoot(string start)
{
    for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
        if (Directory.Exists(Path.Combine(dir.FullName, "Assets", "svg"))) return dir.FullName;
    throw new DirectoryNotFoundException("TestClient/Assets/svg를 찾을 수 없다.");
}
internal sealed record Asset(string Key, int Width, int Height, int Frames, int Fps);
