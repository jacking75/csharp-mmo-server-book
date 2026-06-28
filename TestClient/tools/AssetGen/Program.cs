using SkiaSharp;
using Svg.Skia;

// SVG 리소스를 게임에서 쓰는 PNG 텍스처로 변환한다.
// 사용법: dotnet run --project tools/AssetGen
// 입력:  Assets/svg/*.svg   출력: Textures/*.png  (캔버스 200x320 고정)

const int CanvasW = 200;
const int CanvasH = 320;

// tools/AssetGen/bin/.../ 에서 실행되므로 리포지토리 루트를 거슬러 올라가 찾는다.
string root = FindRepoRoot(AppContext.BaseDirectory);
string svgDir = Path.Combine(root, "Assets", "svg");
string outDir = Path.Combine(root, "Textures");

if (!Directory.Exists(svgDir))
{
    Console.Error.WriteLine($"SVG 폴더를 찾을 수 없습니다: {svgDir}");
    return 1;
}

Directory.CreateDirectory(outDir);

string[] files = Directory.GetFiles(svgDir, "*.svg");
if (files.Length == 0)
{
    Console.Error.WriteLine($"SVG 파일이 없습니다: {svgDir}");
    return 1;
}

int ok = 0;
foreach (string svgPath in files.OrderBy(f => f))
{
    string name = Path.GetFileNameWithoutExtension(svgPath);
    string outPath = Path.Combine(outDir, name + ".png");

    using var svg = new SKSvg();
    if (svg.Load(svgPath) is null || svg.Picture is null)
    {
        Console.Error.WriteLine($"[실패] 로드 불가: {name}");
        continue;
    }

    var info = new SKImageInfo(CanvasW, CanvasH, SKColorType.Rgba8888, SKAlphaType.Unpremul);
    using var bitmap = new SKBitmap(info);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(SKColors.Transparent);
        canvas.DrawPicture(svg.Picture);
    }

    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using (var fs = File.Create(outPath))
        data.SaveTo(fs);

    Console.WriteLine($"[OK] {name}.svg -> Textures/{name}.png");
    ok++;
}

Console.WriteLine($"완료: {ok}/{files.Length} 변환됨 -> {outDir}");

// --preview: 장비를 겹쳐 그린 합성 미리보기를 만들어 정렬을 검증한다.
if (args.Contains("--preview"))
    WritePreview(outDir);

return 0;

static void WritePreview(string outDir)
{
    // 클래스 색(전사=빨강)으로 튜닉을 틴트하고, 게임 렌더러와 같은 순서로 겹친다.
    var layers = new (string key, SKColor tint)[]
    {
        ("body_male", SKColors.White),
        ("tunic_male", new SKColor(192, 57, 43)),
        ("bottom_1", SKColors.White),
        ("top_1", SKColors.White),
        ("shield_1", SKColors.White),
        ("weapon_1", SKColors.White),
        ("hat_1", SKColors.White),
    };

    var info = new SKImageInfo(CanvasW, CanvasH, SKColorType.Rgba8888, SKAlphaType.Premul);
    using var bitmap = new SKBitmap(info);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(new SKColor(30, 30, 42));
        foreach (var (key, tint) in layers)
        {
            string png = Path.Combine(outDir, key + ".png");
            using var src = SKBitmap.Decode(png);
            using var paint = new SKPaint();
            if (tint != SKColors.White)
                paint.ColorFilter = SKColorFilter.CreateBlendMode(tint, SKBlendMode.Modulate);
            canvas.DrawBitmap(src, 0, 0, paint);
        }
    }

    string previewPath = Path.Combine(outDir, "_preview.png");
    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    using var fs = File.Create(previewPath);
    data.SaveTo(fs);
    Console.WriteLine($"[미리보기] {previewPath}");
}

static string FindRepoRoot(string start)
{
    var dir = new DirectoryInfo(start);
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "Assets", "svg")))
            return dir.FullName;
        dir = dir.Parent;
    }
    // 못 찾으면 현재 작업 디렉터리 기준
    return Directory.GetCurrentDirectory();
}
