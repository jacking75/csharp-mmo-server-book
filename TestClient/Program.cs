// 선택적 시작 씬 인자(개발용): login | select | create | field | equip
using var game = new TestClient.GameClient(args.Length > 0 ? args[0] : null);
game.Run();
