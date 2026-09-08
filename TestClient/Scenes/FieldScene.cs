using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TestClient.Core;
using TestClient.Model;
using TestClient.Rendering;
using TestClient.Networking;
using SharedProtocol;
using SharedWorld;

namespace TestClient.Scenes;

/// <summary>바람의나라 스타일 격자 타일맵 필드. 캐릭터는 화면 중앙에 두고 맵을 스크롤한다.</summary>
public sealed class FieldScene : SceneBase
{
    private readonly Character _character;
    private readonly MapData _map;
    private readonly FieldEnterResponse _onlineEntry;

    private Vector2 _worldPos;            // 캐릭터 발 위치(맵 픽셀 좌표)
    private float _phase;                 // 걷기 사이클 위상(라디안)
    private Facing _facing = Facing.Down; // 마지막으로 향한 방향

    private bool _showCollision = true;   // F1로 콜리전 영역 표시 토글
    private bool _prevF1;
    private readonly bool _isOnline;
    private readonly Dictionary<long, OnlinePlayerDisplay> _onlinePlayers = [];
    private readonly Dictionary<long, NpcSnapshot> _onlineNpcs = [];
    private uint _moveSequence;
    private TimeSpan _nextMoveSend;
    private TimeSpan _nextAttackAllowed;
    private TimeSpan _firstSnapshotDeadline;
    private long _routeEpoch;
    private long _lastServerTick;
    private int _mapId;
    private Task<LeaveFieldResponse> _leaveTask;
    private bool _showOnlineEquipment;
    private bool _equipmentSending;
    private string _equipmentCommandId = string.Empty;
    private string _equipmentMessage = string.Empty;
    private EquipmentStateData _equipmentState;
    private ItemCategory _selectedCategory = ItemCategory.All;

    private const float MoveSpeed = 240f; // 픽셀/초
    private const float WalkSpeed = 9f;   // 걷기 위상 속도(rad/s)
    private const float CharScale = 0.35f; // 기존 0.5에서 30% 축소
    private const float FootCanvasY = 308f; // 캔버스에서 발이 닿는 y

    public FieldScene(GameContext ctx, Character character) : base(ctx)
    {
        _character = character;
        _map = BuildSampleMap();
    }

    public FieldScene(GameContext ctx, Character character, FieldEnterResponse onlineEntry) : this(ctx, character)
    {
        _onlineEntry = onlineEntry;
        _isOnline = true;
    }

    public override void Enter()
    {
        // 중앙 길 교차점 위에서 시작한다.
        _worldPos = _isOnline
            ? new Vector2(_onlineEntry.SpawnX, _onlineEntry.SpawnY)
            : new Vector2(20 * _map.TileSize + _map.TileSize / 2f, 14 * _map.TileSize);
        _phase = 0f;
        _mapId = _isOnline ? _onlineEntry.MapId : 1;
        _routeEpoch = 0;
        _lastServerTick = 0;
        _firstSnapshotDeadline = TimeSpan.Zero;
        _showOnlineEquipment = false;
        _equipmentSending = false;
        _equipmentCommandId = string.Empty;
        _equipmentMessage = string.Empty;
        _equipmentState = null;
        _selectedCategory = ItemCategory.All;
    }

    public override void Update(GameTime gameTime)
    {
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        var kb = Keyboard.GetState();

        float dx = 0f, dy = 0f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Left) || kb.IsKeyDown(Keys.A))) dx -= 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Right) || kb.IsKeyDown(Keys.D))) dx += 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Up) || kb.IsKeyDown(Keys.W))) dy -= 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Down) || kb.IsKeyDown(Keys.S))) dy += 1f;

        if (_isOnline)
        {
            if (!_showOnlineEquipment)
            {
                if (kb.IsKeyDown(Keys.Left) || kb.IsKeyDown(Keys.A)) dx -= 1f;
                if (kb.IsKeyDown(Keys.Right) || kb.IsKeyDown(Keys.D)) dx += 1f;
                if (kb.IsKeyDown(Keys.Up) || kb.IsKeyDown(Keys.W)) dy -= 1f;
                if (kb.IsKeyDown(Keys.Down) || kb.IsKeyDown(Keys.S)) dy += 1f;
            }
            ReceiveOnlineEvents();
            foreach (var player in _onlinePlayers.Values) player.Interpolate(dt);
            if (_firstSnapshotDeadline == TimeSpan.Zero) _firstSnapshotDeadline = gameTime.TotalGameTime + TimeSpan.FromSeconds(2);
            if (_lastServerTick == 0 && gameTime.TotalGameTime >= _firstSnapshotDeadline)
            {
                Ctx.Gateway.Disconnect();
                Ctx.Online.Reset();
                Ctx.Scenes.Change(new LoginScene(Ctx));
                return;
            }
            if (_leaveTask is { IsCompleted: true })
            {
                Ctx.Gateway.Disconnect();
                if (_leaveTask.Status == TaskStatus.RanToCompletion && _leaveTask.Result.Result == 0)
                {
                    Ctx.Online.State = OnlineConnectionState.CharacterSelection;
                    Ctx.Scenes.Change(new OnlineCharacterSelectScene(Ctx));
                }
                else
                {
                    Ctx.Online.Reset();
                    Ctx.Scenes.Change(new LoginScene(Ctx));
                }
                return;
            }
            if (_leaveTask is null && gameTime.TotalGameTime >= _nextMoveSend)
            {
                _nextMoveSend = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(50);
                _ = SendMoveAsync((sbyte)Math.Sign(dx), (sbyte)Math.Sign(dy));
            }
        }

        if (_isOnline && _showOnlineEquipment)
        {
            UpdateOnlineEquipment();
            return;
        }

        bool moving = dx != 0f || dy != 0f;

        // 축을 분리해 이동하면 벽에 닿아도 다른 축으로는 미끄러진다.
        if (!_isOnline)
        {
            float step = MoveSpeed * dt;
            float nx = _worldPos.X + dx * step;
            if (CanStand(nx, _worldPos.Y)) _worldPos.X = nx;
            float ny = _worldPos.Y + dy * step;
            if (CanStand(_worldPos.X, ny)) _worldPos.Y = ny;
        }

        // 바라보는 방향(좌우가 상하보다 우선).
        if (dx != 0f)
            _facing = dx < 0f ? Facing.Left : Facing.Right;
        else if (dy < 0f)
            _facing = Facing.Up;
        else if (dy > 0f)
            _facing = Facing.Down;

        _phase = moving ? _phase + WalkSpeed * dt : 0f;

        // F1: 콜리전 영역 표시 토글(눌린 순간만).
        bool f1 = !_isOnline && kb.IsKeyDown(Keys.F1);
        if (f1 && !_prevF1)
            _showCollision = !_showCollision;
        _prevF1 = f1;

        if (Ctx.Input.LeftClicked)
        {
            if (EquipBtn.Contains(Ctx.Input.MousePosition))
            {
                if (_isOnline) OpenOnlineEquipment();
                else Ctx.Scenes.Change(new EquipmentScene(Ctx, _character));
            }
            else if (BackBtn.Contains(Ctx.Input.MousePosition))
            {
                if (_isOnline)
                {
                    Ctx.Online.State = OnlineConnectionState.Leaving;
                    _leaveTask ??= Ctx.Gateway.LeaveFieldAsync(CancellationToken.None);
                }
                else Ctx.Scenes.Change(new CharacterSelectScene(Ctx));
            }
            else if (_isOnline && gameTime.TotalGameTime >= _nextAttackAllowed)
            {
                TryAttackNpcAt(Ctx.Input.MousePosition, CameraFor(_worldPos), gameTime);
            }
        }
    }

    public override void Draw(GameTime gameTime)
    {
        Vector2 camera = CameraFor(_worldPos);
        TileRenderer.Draw(Ctx, _map, camera);
        ObjectRenderer.Draw(Ctx, _map, camera, _showCollision);

        // 캐릭터: 발이 (worldPos - camera)에 오도록 그린다.
        Vector2 feet = _worldPos - camera;
        var topLeft = new Vector2(
            feet.X - CharacterRenderer.CanvasWidth / 2f * CharScale,
            feet.Y - FootCanvasY * CharScale);

        // 측면은 회전 스윙, 정면/뒷모습은 상하 bob만(손발이 좌우로 벌어지지 않게).
        Pose pose;
        if (_phase == 0f)
            pose = Pose.Idle;
        else if (_facing == Facing.Left || _facing == Facing.Right)
            pose = Pose.Walk(_phase);
        else
            pose = Pose.WalkFront(_phase);
        CharacterRenderer.Draw(Ctx, _character, topLeft, CharScale, pose, _facing);
        if (_isOnline)
        {
            foreach (var player in _onlinePlayers.Values.Where(player => player.Snapshot.CharacterId != _onlineEntry.CharacterId))
            {
                var otherFeet = player.Position - camera;
                var otherTopLeft = new Vector2(otherFeet.X - CharacterRenderer.CanvasWidth / 2f * CharScale, otherFeet.Y - FootCanvasY * CharScale);
                CharacterRenderer.Draw(Ctx, player.Character, otherTopLeft, CharScale, Pose.Idle, Facing.Down);
                Ui.Text(Ctx, player.Snapshot.NickName, otherTopLeft - new Vector2(0, 20), Color.White);
            }
            foreach (var npc in _onlineNpcs.Values)
            {
                var position = new Vector2(npc.X, npc.Y) - camera;
                Ui.FillRect(Ctx, new Rectangle((int)position.X - 8, (int)position.Y - 16, 16, 16), Color.Orange);
                Ui.Text(Ctx, $"NPC {npc.NpcId} HP {npc.Hp}/{npc.MaxHp}", position + new Vector2(-16, -34), Color.Gold);
            }
        }

        Ui.Text(Ctx, $"필드 - {_character.Name} ({GameInfo.Name(_character.Gender)} {GameInfo.Name(_character.Class)})",
            new Vector2(20, 16), Color.White);
        Ui.Text(Ctx, $"방향키/WASD 이동   F1 콜리전 표시: {(_showCollision ? "ON" : "OFF")}",
            new Vector2(20, 46), Color.White);
        if (_isOnline && _onlinePlayers.TryGetValue(_onlineEntry.CharacterId, out var self))
            Ui.Text(Ctx, $"HP {self.Snapshot.Hp}/{self.Snapshot.MaxHp}   NPC 클릭으로 공격", new Vector2(20, 76), Color.White);

        Ui.DrawButton(Ctx, EquipBtn, "장비");
        Ui.DrawButton(Ctx, BackBtn, "캐릭터 선택");
        if (_showOnlineEquipment) DrawOnlineEquipment();
    }

    /// <summary>(wx, wy) 픽셀 위치가 선 채로 있을 수 있는 칸인지.</summary>
    private bool CanStand(float wx, float wy)
        => _map.IsWalkable((int)(wx / _map.TileSize), (int)(wy / _map.TileSize));

    private async Task SendMoveAsync(sbyte x, sbyte y)
    {
        try { await Ctx.Gateway.SendMoveInputAsync(++_moveSequence, x, y, CancellationToken.None); }
        catch (Exception) { }
    }

    private void TryAttackNpcAt(Point mouse, Vector2 camera, GameTime gameTime)
    {
        foreach (var npc in _onlineNpcs.Values)
        {
            if (!NpcScreenRect(npc, camera).Contains(mouse)) continue;
            _nextAttackAllowed = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(500);
            _ = SendAttackAsync(npc.NpcId);
            return;
        }
    }

    private async Task SendAttackAsync(long npcId)
    {
        try { await Ctx.Gateway.SendAttackNpcAsync(npcId, CancellationToken.None); }
        catch (Exception) { }
    }

    private static Rectangle NpcScreenRect(NpcSnapshot npc, Vector2 camera)
    {
        var position = new Vector2(npc.X, npc.Y) - camera;
        return new Rectangle((int)position.X - 16, (int)position.Y - 32, 32, 32);
    }

    private void OpenOnlineEquipment()
    {
        _showOnlineEquipment = true;
        _equipmentState = null;
        _equipmentMessage = "인벤토리를 불러오는 중입니다.";
        _ = RequestEquipmentAsync();
    }

    private async Task RequestEquipmentAsync()
    {
        try { await Ctx.Gateway.RequestEquipmentInventoryAsync(CancellationToken.None); }
        catch (Exception exception) { _equipmentMessage = exception.Message; }
    }

    private void UpdateOnlineEquipment()
    {
        if (Ui.Clicked(Ctx, EquipmentCloseButton))
        {
            _showOnlineEquipment = false;
            return;
        }
        for (var tabIndex = 0; tabIndex < GameInfo.Categories.Length; tabIndex++)
        {
            if (!Ui.Clicked(Ctx, CategoryTabButton(tabIndex))) continue;
            _selectedCategory = GameInfo.Categories[tabIndex];
            return;
        }
        if (_equipmentState is null || _equipmentSending) return;

        var items = ItemsInSelectedCategory();
        for (var index = 0; index < items.Length; index++)
        {
            if (!Ui.Clicked(Ctx, ItemCellRect(index))) continue;
            var item = items[index];
            var equipped = _equipmentState.Equipped.Single(value => value.Slot == item.Slot);
            var nextItemId = equipped.CharacterItemId == item.CharacterItemId ? 0 : item.CharacterItemId;
            StartEquipmentChange(item.Slot, nextItemId, equipped.Version);
            return;
        }
    }

    private EquipmentItemData[] ItemsInSelectedCategory()
        => _equipmentState is null ? []
            : _equipmentState.Items.Where(item => _selectedCategory == ItemCategory.All || GameInfo.CategoryOf((EquipSlot)item.Slot) == _selectedCategory)
                .OrderBy(item => item.Slot).ThenBy(item => item.ResourceVariant).ToArray();

    private void StartEquipmentChange(byte slot, long characterItemId, long expectedVersion)
    {
        _equipmentSending = true;
        _equipmentMessage = "장비를 변경하는 중입니다.";
        _equipmentCommandId = Guid.NewGuid().ToString("N");
        _ = SendEquipmentChangeAsync(_equipmentCommandId, slot, characterItemId, expectedVersion);
    }

    private async Task SendEquipmentChangeAsync(string commandId, byte slot, long characterItemId, long expectedVersion)
    {
        try { await Ctx.Gateway.ChangeEquipmentAsync(commandId, slot, characterItemId, expectedVersion, CancellationToken.None); }
        catch (Exception exception)
        {
            _equipmentSending = false;
            _equipmentMessage = exception.Message;
        }
    }

    private void DrawOnlineEquipment()
    {
        Ui.FillRect(Ctx, EquipmentPanel, new Color(22, 22, 32));
        Ui.Border(Ctx, EquipmentPanel, 3, new Color(120, 160, 140));
        Ui.Text(Ctx, "온라인 인벤토리 / 장비", new Vector2(340, 105), Color.White);
        Ui.Text(Ctx, _equipmentMessage, new Vector2(340, 760), new Color(190, 220, 200));

        var preview = new Rectangle(340, 160, 300, 520);
        Ui.FillRect(Ctx, preview, new Color(30, 30, 42));
        CharacterRenderer.Draw(Ctx, _character, new Vector2(350, 190), 1.35f);

        if (_equipmentState is null) return;

        Ui.Text(Ctx, $"골드 {_equipmentState.Gold:N0}", new Vector2(690, 128), new Color(230, 200, 90));

        for (var tabIndex = 0; tabIndex < GameInfo.Categories.Length; tabIndex++)
        {
            var category = GameInfo.Categories[tabIndex];
            Ui.DrawButton(Ctx, CategoryTabButton(tabIndex), GameInfo.Name(category), selected: category == _selectedCategory);
        }

        var items = ItemsInSelectedCategory();
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var equipped = _equipmentState.Equipped.Single(value => value.Slot == item.Slot).CharacterItemId == item.CharacterItemId;
            DrawItemCell(ItemCellRect(index), item, equipped);
        }
        if (items.Length == 0)
            Ui.Text(Ctx, "이 분류에 아이템이 없습니다.", new Vector2(690, 210), new Color(160, 160, 170));

        Ui.DrawButton(Ctx, EquipmentCloseButton, "닫기");
    }

    private void DrawItemCell(Rectangle cell, EquipmentItemData item, bool equipped)
    {
        Ui.FillRect(Ctx, cell, equipped ? new Color(55, 75, 60) : new Color(40, 40, 54));
        Ui.Border(Ctx, cell, equipped ? 4 : 3, GameInfo.RarityColor(item.Rarity));
        var icon = new Rectangle(cell.X + 8, cell.Y + 8, cell.Width - 16, cell.Height - 32);
        Ctx.SpriteBatch.Draw(Ctx.Assets.Get(GameInfo.TexturePrefix((EquipSlot)item.Slot) + "_" + item.ResourceVariant), icon, Color.White);
        Ui.TextCentered(Ctx, GameInfo.Name((EquipSlot)item.Slot), new Rectangle(cell.X, cell.Bottom - 22, cell.Width, 20), new Color(210, 210, 220));
        if (item.EnhanceLevel > 0)
            Ui.Text(Ctx, $"+{item.EnhanceLevel}", new Vector2(cell.X + 4, cell.Y + 4), new Color(255, 220, 120));
    }

    private void ReceiveOnlineEvents()
    {
        while (Ctx.Gateway.TryDequeueEvent(out var networkEvent))
        {
            if (networkEvent.Type == GatewayEventType.WorldSnapshot && networkEvent.Snapshot is not null)
            {
                var snapshot = networkEvent.Snapshot;
                if (snapshot.MapId != _mapId || snapshot.MapDataVersion != MapCatalog.MapDataVersion
                    || snapshot.RouteEpoch < _routeEpoch || (snapshot.RouteEpoch == _routeEpoch && snapshot.ServerTick <= _lastServerTick)) continue;
                _routeEpoch = snapshot.RouteEpoch;
                _lastServerTick = snapshot.ServerTick;
                var playerIds = snapshot.Players.Select(player => player.CharacterId).ToHashSet();
                foreach (var missing in _onlinePlayers.Keys.Where(id => !playerIds.Contains(id)).ToArray()) _onlinePlayers.Remove(missing);
                foreach (var player in snapshot.Players)
                {
                    if (!_onlinePlayers.TryGetValue(player.CharacterId, out var display)) _onlinePlayers[player.CharacterId] = new OnlinePlayerDisplay(player);
                    else display.SetSnapshot(player);
                }
                _onlineNpcs.Clear();
                foreach (var npc in snapshot.Npcs) _onlineNpcs[npc.NpcId] = npc;
                if (_onlinePlayers.TryGetValue(_onlineEntry.CharacterId, out var current))
                {
                    _worldPos = current.Position;
                    _character.ApplyAppearance(current.Snapshot.Appearance);
                }
            }
            else if (networkEvent.Type == GatewayEventType.MapChanged && networkEvent.MapChanged is not null)
            {
                _onlinePlayers.Clear();
                _onlineNpcs.Clear();
                _mapId = networkEvent.MapChanged.MapId;
                _routeEpoch = networkEvent.MapChanged.RouteEpoch;
                _lastServerTick = 0;
                _worldPos = new Vector2(networkEvent.MapChanged.SpawnX, networkEvent.MapChanged.SpawnY);
            }
            else if (networkEvent.Type == GatewayEventType.EquipmentInventory && networkEvent.EquipmentInventory is not null)
            {
                if (networkEvent.EquipmentInventory.Result == 0)
                {
                    _equipmentState = networkEvent.EquipmentInventory.State;
                    _character.ApplyAppearance(_equipmentState.Appearance);
                    _equipmentMessage = "장비를 선택하면 서버에 즉시 저장됩니다.";
                }
                else _equipmentMessage = $"인벤토리를 불러오지 못했습니다. ({networkEvent.EquipmentInventory.Result})";
            }
            else if (networkEvent.Type == GatewayEventType.EquipmentChanged && networkEvent.EquipmentChanged is not null
                     && networkEvent.EquipmentChanged.CommandId == _equipmentCommandId)
            {
                _equipmentSending = false;
                _equipmentState = networkEvent.EquipmentChanged.State;
                if (networkEvent.EquipmentChanged.Result == 0)
                {
                    _character.ApplyAppearance(_equipmentState.Appearance);
                    _equipmentMessage = "장비 변경을 저장했습니다.";
                }
                else _equipmentMessage = $"장비 변경에 실패했습니다. ({networkEvent.EquipmentChanged.Result})";
            }
            else if (networkEvent.Type == GatewayEventType.AppearanceChanged && networkEvent.AppearanceChanged is not null)
            {
                var changed = networkEvent.AppearanceChanged;
                if (changed.CharacterId == _onlineEntry.CharacterId) _character.ApplyAppearance(changed.Appearance);
                if (_onlinePlayers.TryGetValue(changed.CharacterId, out var display)) display.ApplyAppearance(changed.Appearance);
            }
        }
    }

    private sealed class OnlinePlayerDisplay
    {
        public PlayerSnapshot Snapshot { get; private set; }
        public Character Character { get; }
        public Vector2 Position { get; private set; }
        private Vector2 Target { get; set; }
        public OnlinePlayerDisplay(PlayerSnapshot snapshot) { Snapshot = snapshot; Position = Target = new Vector2(snapshot.X, snapshot.Y); Character = TestClient.Model.Character.FromOnline(snapshot.NickName, snapshot.Appearance.BodyType, snapshot.Appearance.ClassCode); Character.ApplyAppearance(snapshot.Appearance); }
        public void SetSnapshot(PlayerSnapshot snapshot) { Snapshot = snapshot; Target = new Vector2(snapshot.X, snapshot.Y); Character.ApplyAppearance(snapshot.Appearance); }
        public void ApplyAppearance(PlayerAppearance appearance) => Character.ApplyAppearance(appearance);
        public void Interpolate(float elapsed) => Position = Vector2.Lerp(Position, Target, MathHelper.Clamp(elapsed / .1f, 0f, 1f));
    }

    /// <summary>캐릭터를 화면 중앙에 두는 카메라. 맵 가장자리에서는 맵 안으로 클램프한다.</summary>
    private Vector2 CameraFor(Vector2 target)
    {
        float maxX = _map.Width * _map.TileSize - Ctx.ScreenWidth;
        float maxY = _map.Height * _map.TileSize - Ctx.ScreenHeight;
        return new Vector2(
            MathHelper.Clamp(target.X - Ctx.ScreenWidth / 2f, 0f, MathHelper.Max(0f, maxX)),
            MathHelper.Clamp(target.Y - Ctx.ScreenHeight / 2f, 0f, MathHelper.Max(0f, maxY)));
    }

    // 화면보다 큰 데모용 필드(40x24, 64px = 2560x1536). 길 교차로 + 호수 + 나무/바위/동굴 입구.
    private static MapData BuildSampleMap()
    {
        var map = new MapData("데모 필드", 40, 24, 64);
        map.Ground.Fill(TileType.Grass);

        // 길: 가로 한 줄(y=12) + 세로 한 줄(x=20)
        for (int x = 0; x < map.Width; x++)
            map.Ground.Set(x, 12, TileType.Road);
        for (int y = 0; y < map.Height; y++)
            map.Ground.Set(20, y, TileType.Road);

        // 호수(막힘 바닥) + 가장자리 모래
        for (int y = 4; y <= 8; y++)
            for (int x = 5; x <= 11; x++)
                map.Ground.Set(x, y, TileType.Water);
        for (int x = 4; x <= 12; x++) { map.Ground.Set(x, 3, TileType.Sand); map.Ground.Set(x, 9, TileType.Sand); }

        // 맵 경계를 절벽으로 둘러 막는다(연속 지형이라 타일이 효율적).
        for (int x = 0; x < map.Width; x++)
        {
            map.Ground.Set(x, 0, TileType.Cliff);
            map.Ground.Set(x, map.Height - 1, TileType.Cliff);
        }
        for (int y = 0; y < map.Height; y++)
        {
            map.Ground.Set(0, y, TileType.Cliff);
            map.Ground.Set(map.Width - 1, y, TileType.Cliff);
        }

        // 개별 오브젝트 배치(콜리전은 Place에서 자동으로 구워진다).
        map.Place(ObjectType.Tree, 8, 14);
        map.Place(ObjectType.Tree, 12, 16);
        map.Place(ObjectType.Tree, 33, 7);
        map.Place(ObjectType.Tree, 3, 18);
        map.Place(ObjectType.Rock, 25, 16);
        map.Place(ObjectType.Rock, 27, 10);
        map.Place(ObjectType.Rock, 15, 6);
        map.Place(ObjectType.CaveEntrance, 34, 3);
        map.Place(ObjectType.CaveEntrance, 6, 20);

        return map;
    }

    private static Rectangle EquipBtn => new(1360, 16, 100, 48);
    private static Rectangle BackBtn => new(1468, 16, 120, 48);
    private static Rectangle EquipmentPanel => new(300, 80, 1050, 740);
    private static Rectangle CategoryTabButton(int index) => new(690 + index * 128, 150, 120, 36);
    private static Rectangle ItemCellRect(int index) => new(690 + index % 6 * 106, 200 + index / 6 * 106, 96, 96);
    private static Rectangle EquipmentCloseButton => new(1110, 745, 180, 52);
}
