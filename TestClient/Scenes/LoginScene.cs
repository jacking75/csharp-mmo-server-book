using Microsoft.Xna.Framework;
using TestClient.Core;

namespace TestClient.Scenes;

/// <summary>로그인 씬. 서버 미연동이라 버튼만 누르면 캐릭터 선택으로 넘어간다.</summary>
public sealed class LoginScene : SceneBase
{
    public LoginScene(GameContext ctx) : base(ctx) { }

    public override void Update(GameTime gameTime)
    {
        if (Ui.Clicked(Ctx, LoginBtn))
            Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
    }

    public override void Draw(GameTime gameTime)
    {
        Ui.TextCentered(Ctx, "MMORPG 테스트 클라이언트",
            new Rectangle(0, 170, Ctx.ScreenWidth, 40), Color.White);
        Ui.TextCentered(Ctx, "(서버 미연동 테스트 빌드)",
            new Rectangle(0, 216, Ctx.ScreenWidth, 30), new Color(170, 170, 190));

        // 장식용 아이디/비밀번호 입력란 (동작하지 않음)
        DrawFakeField("아이디", 300);
        DrawFakeField("비밀번호", 352);

        Ui.DrawButton(Ctx, LoginBtn, "로그인");
    }

    private void DrawFakeField(string label, int y)
    {
        int cx = Ctx.ScreenWidth / 2;
        var box = new Rectangle(cx - 50, y, 240, 36);

        // 라벨은 입력창 왼쪽에 겹치지 않게 배치한다.
        Ui.Text(Ctx, label, new Vector2(cx - 180, y + 7), new Color(180, 180, 200));
        Ui.FillRect(Ctx, box, new Color(35, 35, 45));
        Ui.Border(Ctx, box, 1, new Color(90, 90, 110));
    }

    private Rectangle LoginBtn => new(Ctx.ScreenWidth / 2 - 110, 450, 220, 56);
}
