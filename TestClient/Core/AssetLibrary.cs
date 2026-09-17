using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using TestClient.Rendering;

namespace TestClient.Core;

/// <summary>
/// SVG에서 생성된 PNG 텍스처들을 로드해 키로 제공한다.
/// 키는 파일명(확장자 제외)과 동일. 예: "body_male", "hat_2".
/// </summary>
public sealed class AssetLibrary : IDisposable
{
    private readonly Dictionary<string, Texture2D> _textures = new();
    private readonly Dictionary<string, SpriteSheet> _sheets = new();

    /// <summary>사각형/배경 등을 그리기 위한 1x1 흰색 텍스처.</summary>
    public Texture2D Pixel { get; }

    public AssetLibrary(GraphicsDevice device)
    {
        Pixel = new Texture2D(device, 1, 1);
        Pixel.SetData(new[] { Color.White });

        string dir = Path.Combine(AppContext.BaseDirectory, "Textures");
        try
        {
        foreach (string file in Directory.GetFiles(dir, "*.png"))
        {
            // '_' 로 시작하는 파일은 개발용(예: _preview.png)이므로 게임에 로드하지 않는다.
            if (Path.GetFileName(file).StartsWith('_'))
                continue;

            using var stream = File.OpenRead(file);
            var tex = Texture2D.FromStream(device, stream);
            Premultiply(tex);
            _textures[Path.GetFileNameWithoutExtension(file)] = tex;
        }
        foreach (string file in Directory.GetFiles(dir, "*.json"))
        {
            if (Path.GetFileName(file).StartsWith('_')) continue;
            string key = Path.GetFileNameWithoutExtension(file);
            var sheet = JsonSerializer.Deserialize<SpriteSheet>(File.ReadAllText(file), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (sheet is null || sheet.FrameWidth <= 0 || sheet.FrameHeight <= 0 || sheet.FrameCount is < 1 or > 99 || sheet.Fps is < 1 or > 60
                || !_textures.TryGetValue(key, out var texture) || (long)sheet.FrameWidth * sheet.FrameCount != texture.Width || sheet.FrameHeight != texture.Height)
                throw new InvalidDataException($"잘못된 애니메이션 시트: {file}");
            _sheets.Add(key, sheet);
        }
        }
        catch { Dispose(); throw; }
    }

    public Texture2D Get(string key) => _textures[key];
    public bool Contains(string key) => _textures.ContainsKey(key);
    public int VariantCount(string prefix)
    {
        int count = 0;
        while (Contains($"{prefix}_{count + 1}")) count++;
        return count;
    }
    public SpriteSheet Sheet(string key) => _sheets[key];

    public void Draw(SpriteBatch batch, string key, Rectangle destination, float time = 0, Color? color = null,
        bool loop = true, SpriteEffects effects = SpriteEffects.None)
    {
        Rectangle? frame = _sheets.TryGetValue(key, out var sheet) ? sheet.Frame(time, loop) : null;
        batch.Draw(Get(key), destination, frame, color ?? Color.White, 0, Vector2.Zero, effects, 0);
    }

    public void Dispose()
    {
        foreach (var texture in _textures.Values) texture.Dispose();
        _textures.Clear();
        _sheets.Clear();
        Pixel.Dispose();
    }

    // Texture2D.FromStream 은 알파를 곱하지 않은 상태로 로드하므로,
    // SpriteBatch 의 기본 AlphaBlend 와 맞추기 위해 미리 곱해준다(테두리 검은 띠 방지).
    private static void Premultiply(Texture2D tex)
    {
        var data = new Color[tex.Width * tex.Height];
        tex.GetData(data);
        for (int i = 0; i < data.Length; i++)
        {
            var c = data[i];
            data[i] = Color.FromNonPremultiplied(c.R, c.G, c.B, c.A);
        }
        tex.SetData(data);
    }
}
