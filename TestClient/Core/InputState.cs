using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace TestClient.Core;

/// <summary>마우스 클릭 등 입력을 프레임 단위로 추적한다.</summary>
public sealed class InputState
{
    private readonly GameWindow _window;
    private readonly int _designWidth;
    private readonly int _designHeight;

    private MouseState _cur;
    private MouseState _prev;

    public InputState(GameWindow window, int designWidth, int designHeight)
    {
        _window = window;
        _designWidth = designWidth;
        _designHeight = designHeight;
    }

    /// <summary>
    /// 마우스 위치를 UI 디자인 좌표(1280x720)로 변환해 반환한다.
    /// 창을 리사이즈/최대화하거나 DPI로 클라이언트 크기가 달라져도 UI와 정확히 맞춘다.
    /// (렌더링은 디자인 공간을 창에 맞춰 스케일하므로, 마우스는 그 역변환을 적용한다.)
    /// </summary>
    public Point MousePosition
    {
        get
        {
            var bounds = _window.ClientBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
                return new Point(_cur.X, _cur.Y);

            int x = (int)(_cur.X * (_designWidth / (float)bounds.Width));
            int y = (int)(_cur.Y * (_designHeight / (float)bounds.Height));
            return new Point(x, y);
        }
    }

    /// <summary>이번 프레임에 왼쪽 버튼이 새로 눌렸는가.</summary>
    public bool LeftClicked => _cur.LeftButton == ButtonState.Pressed && _prev.LeftButton == ButtonState.Released;

    public void Update()
    {
        _prev = _cur;
        _cur = Mouse.GetState();
    }
}
