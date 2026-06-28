using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace TestClient.Core;

/// <summary>
/// SVG에서 생성된 PNG 텍스처들을 로드해 키로 제공한다.
/// 키는 파일명(확장자 제외)과 동일. 예: "body_male", "hat_2".
/// </summary>
public sealed class AssetLibrary
{
    private readonly Dictionary<string, Texture2D> _textures = new();

    /// <summary>사각형/배경 등을 그리기 위한 1x1 흰색 텍스처.</summary>
    public Texture2D Pixel { get; }

    public AssetLibrary(GraphicsDevice device)
    {
        Pixel = new Texture2D(device, 1, 1);
        Pixel.SetData(new[] { Color.White });

        string dir = Path.Combine(AppContext.BaseDirectory, "Textures");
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
    }

    public Texture2D Get(string key) => _textures[key];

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
