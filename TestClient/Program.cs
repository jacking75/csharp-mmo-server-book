using System;
using System.Linq;

// 선택적 시작 씬 인자(개발용): login | select | create | field | frost | cave | dialogue | equip | assets | wardrobe | wardrobe-back | wardrobe-side | weapons
var clientOnlySmoke = args.Contains("--client-only-smoke", StringComparer.Ordinal);
if (clientOnlySmoke)
{
    TestClient.ClientOnlySmoke.Run();
    return;
}
var startScene = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal));
var capture = args.FirstOrDefault(argument => argument.StartsWith("--capture=", StringComparison.Ordinal))?[10..];
using var game = new TestClient.GameClient(startScene, capture);
game.Run();
