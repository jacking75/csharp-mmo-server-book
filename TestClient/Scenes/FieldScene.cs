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
public sealed partial class FieldScene : SceneBase
{
    private readonly Character _character;
    private readonly FieldEnterResponse _onlineEntry;
    private readonly int _previewMapId;
    private readonly int _previewServiceId;

    private MapDefinition _map;           // 서버와 공유하는 현재 맵 자료
    private Minimap _minimap;
    private Vector2 _worldPos;            // 캐릭터 발 위치(맵 픽셀 좌표)
    private float _phase;                 // 걷기 사이클 위상(라디안)
    private Facing _facing = Facing.Down; // 마지막으로 향한 방향

    private bool _showCollision;          // F1로 콜리전 영역 표시 토글
    private bool _prevF1;
    // 채널 변경. F2로 월드가 알려 준 채널 목록을 차례로 돈다.
    private bool _prevF2;
    private int _channelId;
    private string _channelMessage = string.Empty;
    private TimeSpan _channelMessageUntil;
    private readonly bool _isOnline;
    private readonly OnlineVision _vision = new();
    private readonly EffectPlayer _effects = new();
    private Vector2 _dustPosition;
    private float _nextDustAt;
    // 서버가 아직 반영했다고 알려 주지 않은 내 입력. 보정할 때 이 목록을 다시 적용한다.
    private readonly List<(uint Sequence, sbyte X, sbyte Y)> _pendingInputs = [];
    private float _moveSpeed = DefaultMoveSpeed; // 서버가 알려 준 내 현재 속도(직업·버프 반영)
    private uint _moveSequence;
    private TimeSpan _nextMoveSend;
    private TimeSpan _nextAttackAllowed;
    private TimeSpan _firstSnapshotDeadline;
    private int _mapId;
    // 재접속 상태. 끊긴 뒤 재개 토큰으로 다시 붙는 동안 화면은 안내만 띄운다.
    private bool _reconnecting;
    private int _reconnectAttempt;
    private TimeSpan _nextReconnectAt;
    private TimeSpan _reconnectDeadline;
    private Task<bool> _reconnectTask;
    private Task<LeaveFieldResponse> _leaveTask;
    private bool _showOnlineEquipment;
    private bool _equipmentSending;
    private string _equipmentCommandId = string.Empty;
    private string _equipmentMessage = string.Empty;
    private EquipmentStateData _equipmentState;
    private ItemCategory _selectedCategory = ItemCategory.All;
    private SkillData[] _skills = [];
    private readonly Dictionary<int, TimeSpan> _skillReadyAt = [];  // 서버가 알려 준 재사용 대기 시각
    private readonly bool[] _skillKeyDown = new bool[MaxSkillSlots];
    private long _targetNpcId;
    private bool _dead;                   // 서버가 알려 준 사망 상태. 살아날 때까지 입력이 막힌다.
    private TimeSpan _elapsed;            // DrawStatus가 gameTime을 받지 않아 Update에서 눈금만 남겨 둔다.
    private TimeSpan _reviveAllowedAt;
    private bool _prevReviveKey;
    private CharacterProgress _progress;  // 서버가 계산한 레벨·경험치·골드·최종 능력치
    private string _skillMessage = string.Empty;
    private TimeSpan _skillMessageUntil;
    private TimeSpan _nextSkillListRequest;
    // 오브젝트 사이에 끼워 그릴 캐릭터·NPC. 매 프레임 발치 y로 정렬한다.
    private readonly List<(float FeetY, Action Draw)> _actors = [];

    private const int MaxSkillSlots = 9;  // 1~9 키에 하나씩 붙인다
    private const float DefaultMoveSpeed = 240f; // 픽셀/초. 서버가 EntityDelta 로 실제 속도를 알려 주기 전의 값이다.
    private const int MaxPendingInputs = 40;     // 20Hz 로 2초치. 이만큼 쌓이도록 서버가 반영하지 않으면 입력이 거절되고 있는 것이다.
    private const float ServerTickMs = 50f;          // 서버 게임 루프 주기. 예측이 서버와 같은 눈금으로 움직여야 한다.
    private const float ReconcileToleranceSquared = 4f; // 2픽셀. 이보다 작은 차이는 보정하지 않는다.
    private const int ResumeGraceSeconds = 60;       // 서버가 캐릭터를 붙잡아 두는 시간.
    private const float WalkSpeed = 9f;   // 걷기 위상 속도(rad/s)
    private const float CharScale = 0.35f; // 기존 0.5에서 30% 축소
    private const float FootCanvasY = 308f; // 캔버스에서 발이 닿는 y

    public FieldScene(GameContext ctx, Character character, int previewMapId = 1, int previewServiceId = 0) : base(ctx)
    {
        _character = character;
        _previewMapId = previewMapId;
        _previewServiceId = previewServiceId;
    }

    public FieldScene(GameContext ctx, Character character, FieldEnterResponse onlineEntry) : this(ctx, character)
    {
        _onlineEntry = onlineEntry;
        _isOnline = true;
    }

    public override void Enter()
    {
        _mapId = _isOnline ? _onlineEntry.MapId : _previewMapId;
        _channelId = _isOnline ? _onlineEntry.ChannelId : 0;
        _map = MapFor(_mapId);
        // 오프라인에서는 맵이 정한 기본 Spawn(마을 광장 위)에서 시작한다.
        _worldPos = _isOnline
            ? new Vector2(_onlineEntry.SpawnX, _onlineEntry.SpawnY)
            : new Vector2(_map.SpawnX, _map.SpawnY);
        _phase = 0f;
        _dustPosition = _worldPos;
        _nextDustAt = 0;
        _vision.Reset(_mapId, 0);
        _effects.Clear();
        _pendingInputs.Clear();
        _firstSnapshotDeadline = TimeSpan.Zero;
        _reconnecting = false;
        _reconnectAttempt = 0;
        _reconnectTask = null;
        _showOnlineEquipment = false;
        _equipmentSending = false;
        _equipmentCommandId = string.Empty;
        _equipmentMessage = string.Empty;
        _equipmentState = null;
        _selectedCategory = ItemCategory.All;
        _skills = [];
        _skillReadyAt.Clear();
        _targetNpcId = 0;
        _skillMessage = string.Empty;
        _nextSkillListRequest = TimeSpan.Zero;
        _channelMessage = string.Empty;
        ResetServices();
        if (!_isOnline && _previewServiceId > 0 && _map.Services.FirstOrDefault(npc => npc.Id == _previewServiceId) is { } service)
            OpenService(service);
    }

    public override void Leave()
    {
        _minimap?.Dispose();
        _minimap = null;
    }

    public override void Update(GameTime gameTime)
    {
        float dt = (float)gameTime.ElapsedGameTime.TotalSeconds;
        _elapsed = gameTime.TotalGameTime;
        var kb = Keyboard.GetState();

        float dx = 0f, dy = 0f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Left) || kb.IsKeyDown(Keys.A))) dx -= 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Right) || kb.IsKeyDown(Keys.D))) dx += 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Up) || kb.IsKeyDown(Keys.W))) dy -= 1f;
        if (!_isOnline && (kb.IsKeyDown(Keys.Down) || kb.IsKeyDown(Keys.S))) dy += 1f;

        if (_isOnline)
        {
            if (!_showOnlineEquipment && _service is null && !_dead)
            {
                if (kb.IsKeyDown(Keys.Left) || kb.IsKeyDown(Keys.A)) dx -= 1f;
                if (kb.IsKeyDown(Keys.Right) || kb.IsKeyDown(Keys.D)) dx += 1f;
                if (kb.IsKeyDown(Keys.Up) || kb.IsKeyDown(Keys.W)) dy -= 1f;
                if (kb.IsKeyDown(Keys.Down) || kb.IsKeyDown(Keys.S)) dy += 1f;
            }

            // 부활은 자동이 아니라 요청이다. 대기 시간은 서버가 다시 판정하므로 여기서는 키 입력만 보낸다.
            var reviveKey = kb.IsKeyDown(Keys.R);
            if (_dead && reviveKey && !_prevReviveKey && _leaveTask is null) _ = RequestReviveAsync();
            _prevReviveKey = reviveKey;
            ReceiveOnlineEvents(gameTime);
            // 남의 캐릭터는 두 갱신 사이를 메워 그린다. 내 캐릭터만 예측으로 즉시 움직인다.
            _vision.Interpolate(dt);
            if (_reconnecting)
            {
                if (!UpdateReconnect(gameTime)) return;
            }
            if (_firstSnapshotDeadline == TimeSpan.Zero) _firstSnapshotDeadline = gameTime.TotalGameTime + TimeSpan.FromSeconds(2);
            if (!_vision.HasServerState && !_reconnecting && gameTime.TotalGameTime >= _firstSnapshotDeadline)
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
            if (_leaveTask is null && !_reconnecting && gameTime.TotalGameTime >= _nextMoveSend)
            {
                _nextMoveSend = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(ServerTickMs);
                SendAndPredictMove((sbyte)Math.Sign(dx), (sbyte)Math.Sign(dy));
            }
            // Field가 아직 스킬 정의를 못 읽었을 수 있으므로 목록이 빌 동안 다시 물어본다.
            if (_leaveTask is null && !_reconnecting && _skills.Length == 0 && gameTime.TotalGameTime >= _nextSkillListRequest)
            {
                _nextSkillListRequest = gameTime.TotalGameTime + TimeSpan.FromSeconds(3);
                _ = RequestSkillListAsync();
            }
        }

        if (UpdateServices(kb)) return;

        if (_isOnline && _showOnlineEquipment)
        {
            UpdateOnlineEquipment();
            return;
        }

        bool moving = dx != 0f || dy != 0f;

        // 축을 분리해 이동하면 벽에 닿아도 다른 축으로는 미끄러진다.
        if (!_isOnline)
        {
            float step = _moveSpeed * dt;
            float nx = _worldPos.X + dx * step;
            if (CanStand(nx, _worldPos.Y)) _worldPos.X = nx;
            float ny = _worldPos.Y + dy * step;
            if (CanStand(_worldPos.X, ny)) _worldPos.Y = ny;
        }

        if (!_isOnline && MapCatalog.TryGetPortal(_mapId, _worldPos.X, _worldPos.Y, out var portal))
        {
            _mapId = portal.TargetMapId;
            _map = MapFor(_mapId);
            _worldPos = new Vector2(portal.TargetX, portal.TargetY);
            _minimap?.Dispose();
            _minimap = null;
            _effects.Clear();
            _service = null;
            return;
        }

        // 바라보는 방향(좌우가 상하보다 우선).
        if (dx != 0f)
            _facing = dx < 0f ? Facing.Left : Facing.Right;
        else if (dy < 0f)
            _facing = Facing.Up;
        else if (dy > 0f)
            _facing = Facing.Down;

        _phase = moving ? _phase + WalkSpeed * dt : 0f;
        float now = (float)gameTime.TotalGameTime.TotalSeconds;
        if (moving && Vector2.DistanceSquared(_worldPos, _dustPosition) is > 64 and < 16384 && now >= _nextDustAt)
        {
            _effects.Play(Ctx, "fx_dust", _worldPos, now);
            _nextDustAt = now + .15f;
            _dustPosition = _worldPos;
        }
        else if (!moving || Vector2.DistanceSquared(_worldPos, _dustPosition) >= 16384) _dustPosition = _worldPos;

        // F1: 콜리전 영역 표시 토글(눌린 순간만).
        bool f1 = kb.IsKeyDown(Keys.F1);
        if (f1 && !_prevF1)
            _showCollision = !_showCollision;
        _prevF1 = f1;

        // F2: 다음 채널로 옮긴다. 재접속 중이거나 죽어 있을 때는 보내지 않는다.
        bool f2 = kb.IsKeyDown(Keys.F2);
        if (f2 && !_prevF2 && _isOnline && !_reconnecting && !_dead) RequestNextChannel(gameTime);
        _prevF2 = f2;

        if (_isOnline) UpdateSkillKeys(kb, gameTime);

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
            else if (_isOnline && !_dead && gameTime.TotalGameTime >= _nextAttackAllowed)
            {
                TryAttackNpcAt(Ctx.Input.MousePosition, CameraFor(_worldPos), gameTime);
            }
        }
    }

    public override void Draw(GameTime gameTime)
    {
        Vector2 camera = CameraFor(_worldPos);
        float time = (float)gameTime.TotalGameTime.TotalSeconds;

        TileRenderer.Draw(Ctx, _map, camera, time);
        DrawTargetMarker(camera, time);
        DrawWorldEntities(camera, time);
        _effects.Draw(Ctx, camera, time);
        if (_isOnline)
            foreach (var actor in _vision.Players.Values)
                if (!actor.Dead) EffectPlayer.DrawBuffs(Ctx, (actor.CharacterId == _onlineEntry.CharacterId ? _worldPos : actor.Position) - camera, actor.Buffs, time);
        DrawMinimap(camera);
        DrawStatus();
        DrawSkillBar(gameTime);
        DrawBuffs();

        Ui.DrawButton(Ctx, EquipBtn, "장비");
        Ui.DrawButton(Ctx, BackBtn, "캐릭터 선택");
        if (_showOnlineEquipment) DrawOnlineEquipment();
        DrawServices();
    }

    /// <summary>
    /// 월드가 알려 준 채널 목록에서 다음 채널로 옮겨 달라고 요청한다.
    /// 목록은 로그인 때 받은 것이라 그동안 채널이 늘거나 줄었을 수 있다 — 없는 채널은 서버가 거절한다.
    /// </summary>
    private void RequestNextChannel(GameTime gameTime)
    {
        var channels = Ctx.Online.Worlds.FirstOrDefault(world => world.Id == Ctx.Online.SelectedWorldId)?.Channels ?? [];
        if (channels.Count < 2)
        {
            _channelMessage = "이 월드에는 채널이 하나뿐입니다.";
            _channelMessageUntil = gameTime.TotalGameTime + TimeSpan.FromSeconds(3);
            return;
        }

        var index = channels.IndexOf(_channelId);
        var next = channels[(index < 0 ? 0 : index + 1) % channels.Count];
        if (next == _channelId) return;
        _channelMessage = $"{next}채널로 이동하는 중...";
        _channelMessageUntil = gameTime.TotalGameTime + TimeSpan.FromSeconds(4);
        _ = Ctx.Gateway.SendChannelChangeAsync(next, CancellationToken.None);
    }

    // 지정한 대상 발밑에 표식을 그린다.
    private void DrawTargetMarker(Vector2 camera, float time)
    {
        if (!_isOnline || !_vision.Npcs.TryGetValue(_targetNpcId, out var target)) return;
        var position = target.Position - camera;
        var pulse = 0.6f + 0.4f * MathF.Sin(time * 5f);
        Ctx.Assets.Draw(Ctx.SpriteBatch, "icon_mark_target", new Rectangle((int)position.X - 32, (int)position.Y - 16, 64, 32), color: Color.White * (.7f + .3f * pulse));
    }

    /// <summary>스킬 창은 1~9 키에 대응하고 쿨다운을 아래에서 위로 채워 보여 준다.</summary>
    private void DrawSkillBar(GameTime gameTime)
    {
        if (!_isOnline || _skills.Length == 0) return;

        for (var index = 0; index < _skills.Length; index++)
        {
            var skill = _skills[index];
            var slot = SkillSlotRect(index);
            var remaining = Remaining(skill, gameTime);

            Ui.FillRect(Ctx, slot, new Color(20, 22, 30) * 0.9f);
            Ui.Border(Ctx, slot, 3, SkillColor(skill));
            Ctx.Assets.Draw(Ctx.SpriteBatch, $"icon_skill_{skill.SkillId}", new Rectangle(slot.Center.X - 26, slot.Y + 5, 52, 52));
            Ui.Text(Ctx, $"{index + 1}", new Vector2(slot.X + 6, slot.Y + 4), new Color(210, 210, 220));
            Ui.TextCentered(Ctx, skill.Name, new Rectangle(slot.X, slot.Bottom - 29, slot.Width, 24), Color.White);

            if (remaining <= TimeSpan.Zero) continue;
            var ratio = (float)(remaining.TotalMilliseconds / Math.Max(1, skill.CooldownMs));
            var cover = (int)(slot.Height * Math.Clamp(ratio, 0f, 1f));
            Ui.FillRect(Ctx, new Rectangle(slot.X, slot.Bottom - cover, slot.Width, cover), Color.Black * 0.55f);
            Ui.TextCentered(Ctx, $"{remaining.TotalSeconds:0.0}", slot, new Color(255, 220, 150));
        }

        if (!string.IsNullOrEmpty(_skillMessage) && gameTime.TotalGameTime <= _skillMessageUntil)
            Ui.TextCentered(Ctx, _skillMessage, new Rectangle(0, SkillBarTop - 34, Ctx.ScreenWidth, 28), new Color(255, 226, 170));
    }

    // 나에게 걸린 버프를 남은 시간과 함께 보여 준다.
    private void DrawBuffs()
    {
        if (!_isOnline || !_vision.Players.TryGetValue(_onlineEntry.CharacterId, out var self)) return;

        for (var index = 0; index < self.Buffs.Length; index++)
        {
            var buff = self.Buffs[index];
            var box = new Rectangle(20, 150 + index * 34, 250, 30);
            Ui.FillRect(Ctx, box, new Color(30, 46, 40) * 0.85f);
            Ui.Border(Ctx, box, 2, new Color(120, 210, 160));
            string buffIcon = (SkillBuffKind)buff.BuffKind switch { SkillBuffKind.AttackPower => "attack", SkillBuffKind.MoveSpeed => "speed", _ => "defense" };
            Ctx.Assets.Draw(Ctx.SpriteBatch, "icon_buff_" + buffIcon, new Rectangle(box.X + 3, box.Y + 2, 26, 26));
            Ui.Text(Ctx, $"{BuffName((SkillBuffKind)buff.BuffKind)} +{buff.Value}%  {buff.RemainMs / 1000f:0.0}s",
                new Vector2(box.X + 34, box.Y + 4), new Color(200, 240, 215));
        }
    }

    private static string BuffName(SkillBuffKind kind) => kind switch
    {
        SkillBuffKind.AttackPower => "공격력",
        SkillBuffKind.MoveSpeed => "이동 속도",
        SkillBuffKind.Defense => "방어",
        _ => "버프",
    };

    private static string SkillEffectText(SkillData skill) => (SkillKind)skill.Kind switch
    {
        SkillKind.Damage => $"피해 {skill.Power}",
        SkillKind.Heal => $"회복 {skill.Power}",
        _ => $"{BuffName((SkillBuffKind)skill.BuffKind)} +{skill.BuffValue}%",
    };

    private static Color SkillColor(SkillData skill) => (SkillKind)skill.Kind switch
    {
        SkillKind.Damage => new Color(214, 108, 92),
        SkillKind.Heal => new Color(120, 200, 130),
        _ => new Color(130, 170, 230),
    };

    /// <summary>
    /// 오브젝트와 캐릭터·NPC를 발치 y 순서로 섞어 그린다.
    /// 맵 오브젝트가 이미 발치 순으로 정렬돼 있어 캐릭터만 사이에 끼우면 나무·집 뒤로 걸어 들어간다.
    /// </summary>
    private void DrawWorldEntities(Vector2 camera, float time)
    {
        _actors.Clear();
        _actors.Add((_worldPos.Y, () => DrawCharacter(_character, _worldPos - camera, CurrentPose(), _facing)));
        if (_isOnline)
        {
            foreach (var player in _vision.Players.Values.Where(player => player.CharacterId != _onlineEntry.CharacterId))
                _actors.Add((player.Position.Y, () => DrawOnlinePlayer(player, camera)));
            foreach (var npc in _vision.Npcs.Values)
                _actors.Add((npc.Position.Y, () => NpcRenderer.Draw(Ctx, npc, npc.Position - camera, time)));
        }
        foreach (var service in _map.Services)
            _actors.Add((service.Y, () => DrawServiceNpc(service, camera)));
        _actors.Sort((left, right) => left.FeetY.CompareTo(right.FeetY));

        int drawn = 0;
        foreach (var actor in _actors)
        {
            drawn = ObjectRenderer.DrawUntil(Ctx, _map, camera, drawn, actor.FeetY, _showCollision, time);
            actor.Draw();
        }
        ObjectRenderer.DrawUntil(Ctx, _map, camera, drawn, float.MaxValue, _showCollision, time);
    }

    /// <summary>발이 <paramref name="feet"/>(화면 좌표)에 오도록 캐릭터와 그림자를 그린다.</summary>
    private void DrawCharacter(Character character, Vector2 feet, in Pose pose, Facing facing)
    {
        Ui.FillEllipse(Ctx, new Rectangle((int)feet.X - 24, (int)feet.Y - 9, 48, 16), Color.Black * 0.25f);
        var topLeft = new Vector2(
            feet.X - CharacterRenderer.CanvasWidth / 2f * CharScale,
            feet.Y - FootCanvasY * CharScale);
        CharacterRenderer.Draw(Ctx, character, topLeft, CharScale, pose, facing);
    }

    private void DrawOnlinePlayer(OnlinePlayerView player, Vector2 camera)
    {
        Vector2 feet = player.Position - camera;
        var facing = Pose.Direction(player.Facing);
        var pose = player.ActionPose ?? (!player.Moving ? Pose.Idle : facing is Facing.Left or Facing.Right ? Pose.Walk(player.Age * WalkSpeed) : Pose.WalkFront(player.Age * WalkSpeed));
        DrawCharacter(player.Character, feet, pose, facing);
        NameTagRenderer.Draw(Ctx, player.NickName, new Vector2(feet.X, feet.Y - FootCanvasY * CharScale - 6),
            player.Hp, player.MaxHp, Color.White);
    }

    // 측면은 회전 스윙, 정면/뒷모습은 상하 bob만(손발이 좌우로 벌어지지 않게).
    private Pose CurrentPose()
    {
        if (_isOnline && _vision.Players.TryGetValue(_onlineEntry.CharacterId, out var self) && self.ActionPose is { } action) return action;
        if (_phase == 0f) return Pose.Idle;
        return _facing is Facing.Left or Facing.Right ? Pose.Walk(_phase) : Pose.WalkFront(_phase);
    }

    private void DrawMinimap(Vector2 camera)
    {
        if (_minimap is null || _minimap.MapId != _map.MapId)
        {
            _minimap?.Dispose();
            _minimap = new Minimap(Ctx.SpriteBatch.GraphicsDevice, _map);
        }

        _minimap.Draw(Ctx, camera);
        if (_isOnline)
        {
            foreach (var player in _vision.Players.Values.Where(player => player.CharacterId != _onlineEntry.CharacterId))
                _minimap.DrawEntity(Ctx, player.Position, new Color(120, 200, 255), 5);
            foreach (var npc in _vision.Npcs.Values)
                _minimap.DrawEntity(Ctx, npc.Position, new Color(255, 170, 60), 5);
        }
        _minimap.DrawEntity(Ctx, _worldPos, Color.White, 7);
    }

    private void DrawStatus()
    {
        string gender = _character.Gender == Gender.Male ? "male" : "female";
        Ctx.Assets.Draw(Ctx.SpriteBatch, $"portrait_{gender}_{_character.Class.ToString().ToLowerInvariant()}", new Rectangle(16, 180, 64, 64));
        if (_isOnline && _vision.Players.TryGetValue(_onlineEntry.CharacterId, out var hpView))
        {
            var hpBar = new Rectangle(88, 193, 224, 28);
            Ui.FillRect(Ctx, hpBar, new Color(36, 30, 30));
            Ui.FillRect(Ctx, new Rectangle(hpBar.X + 5, hpBar.Y + 5, (int)(214 * Math.Clamp(hpView.Hp / (float)Math.Max(1, hpView.MaxHp), 0, 1)), 18), new Color(175, 63, 58));
            Ui.NineSlice(Ctx, "ui_hp_bar_frame", hpBar, border: 8, drawCenter: false);
        }
        if (_isOnline && !_showOnlineEquipment && !_dead)
        {
            var mouseWorld = Ctx.Input.MousePosition.ToVector2() + CameraFor(_worldPos);
            if (_vision.Npcs.Values.Any(npc => Vector2.DistanceSquared(mouseWorld, npc.Position - new Vector2(0, 25)) < 1600)) Ctx.CursorKey = "cursor_attack";
        }
        Ui.FillRect(Ctx, new Rectangle(12, 8, 700, _isOnline ? 156 : 96), Color.Black * 0.4f);
        Ui.Text(Ctx, $"필드 - {_character.Name} ({GameInfo.Name(_character.Gender)} {GameInfo.Name(_character.Class)})",
            new Vector2(20, 16), Color.White);
        Ui.Text(Ctx, $"{_map.Name}  {_map.Width}x{_map.Height} 타일   내 위치 ({(int)_worldPos.X}, {(int)_worldPos.Y})",
            new Vector2(20, 46), new Color(190, 220, 205));
        Ui.Text(Ctx, $"방향키/WASD 이동   F1 콜리전 표시: {(_showCollision ? "ON" : "OFF")}"
                + (_isOnline ? $"   F2 다음 채널 (지금 {_channelId}채널)" : string.Empty),
            new Vector2(20, 76), Color.White);
        if (_isOnline && _channelMessageUntil > _elapsed)
            Ui.TextCentered(Ctx, _channelMessage, new Rectangle(0, Ctx.ScreenHeight - 120, Ctx.ScreenWidth, 30), new Color(200, 220, 255));
        if (_reconnecting)
            Ui.TextCentered(Ctx, $"연결이 끊겼습니다. 다시 연결하는 중입니다... ({_reconnectAttempt}회)",
                new Rectangle(0, Ctx.ScreenHeight / 2 - 120, Ctx.ScreenWidth, 30), new Color(255, 200, 140));
        if (!_isOnline || !_vision.Players.TryGetValue(_onlineEntry.CharacterId, out var self)) return;

        // "같은 맵 캐릭터"가 아니라 "시야 안 캐릭터"다. AOI가 들어오면서 클라이언트가 아는 범위가 좁아졌다.
        Ui.Text(Ctx, $"Lv.{self.Level}  HP {self.Hp}/{self.MaxHp}   NPC 클릭 공격·대상 지정   1~9 스킬   시야 안 캐릭터 {_vision.Players.Count}  NPC {_vision.Npcs.Count}",
            new Vector2(20, 106), Color.White);
        // 레벨·경험치·골드와 최종 능력치는 모두 서버가 계산해 보내 준 값이다. 클라이언트는 표시만 한다.
        Ui.Text(Ctx, _progress is null
                ? "성장 정보를 기다리는 중..."
                : $"EXP {_progress.Exp}/{(_progress.NeedExp == 0 ? "MAX" : _progress.NeedExp.ToString())}   골드 {_progress.Gold}   공격 {_progress.Attack}  방어 {_progress.Defence}",
            new Vector2(20, 136), new Color(230, 210, 140));

        if (!_dead) return;
        var remain = _reviveAllowedAt > _elapsed ? _reviveAllowedAt - _elapsed : TimeSpan.Zero;
        var box = new Rectangle(Ctx.ScreenWidth / 2 - 200, Ctx.ScreenHeight / 2 - 40, 400, 80);
        Ui.FillRect(Ctx, box, Color.Black * 0.72f);
        Ui.Text(Ctx, "사망했습니다", new Vector2(box.X + 24, box.Y + 14), new Color(255, 120, 120));
        Ui.Text(Ctx, remain > TimeSpan.Zero ? $"{remain.TotalSeconds:F1}초 후 R 키로 부활" : "R 키를 눌러 부활",
            new Vector2(box.X + 24, box.Y + 44), Color.White);
    }

    /// <summary>(wx, wy) 픽셀 위치가 선 채로 있을 수 있는 칸인지.</summary>
    private bool CanStand(float wx, float wy) => MapCatalog.IsWalkable(_mapId, wx, wy);

    // 알 수 없는 MapId는 서버의 MapDataVersion 검사가 걸러 주므로 마을 맵으로 되돌린다.
    private static MapDefinition MapFor(int mapId)
    {
        if (MapCatalog.TryGet(mapId, out var map)) return map;
        MapCatalog.TryGet(1, out var village);
        return village;
    }

    // ---- 클라이언트 예측과 서버 보정 --------------------------------------------------
    //
    // 서버가 권위를 갖는 것은 그대로 두고, 조작감만 되찾는 표준 기법 세 가지를 쓴다.
    //
    //   예측(prediction)   — 입력을 보내면서 그 결과를 화면에 즉시 적용한다. 왕복을 기다리지 않는다.
    //   보정(reconciliation) — 서버가 "여기까지 반영했다"고 알려 주면 그 위치로 되돌린 뒤,
    //                          아직 반영되지 않은 입력만 다시 적용한다.
    //   보간(interpolation) — 남의 캐릭터는 갱신 사이를 메워 그린다(OnlineVision.Interpolate).
    //
    // 예측 계산은 서버의 이동 계산(FieldWorld.Tick)과 같은 식이어야 한다. 다르면 매번 보정이 일어나
    // 캐릭터가 떨린다. 그래서 한 번 보낼 때 서버 한 틱만큼만 움직인다.

    private void SendAndPredictMove(sbyte x, sbyte y)
    {
        var sequence = ++_moveSequence;
        _pendingInputs.Add((sequence, x, y));
        ApplyInput(x, y);
        _ = SendMoveAsync(sequence, x, y);
    }

    private async Task SendMoveAsync(uint sequence, sbyte x, sbyte y)
    {
        try { await Ctx.Gateway.SendMoveInputAsync(sequence, x, y, CancellationToken.None); }
        catch (Exception) { }
    }

    /// <summary>서버의 한 틱과 같은 이동을 적용한다. 축을 나눠 판정하는 것까지 서버와 같다.</summary>
    private void ApplyInput(sbyte x, sbyte y)
    {
        if (x == 0 && y == 0) return;
        var scale = x != 0 && y != 0 ? 0.70710678f : 1f;
        var distance = _moveSpeed * (ServerTickMs / 1000f) * scale;
        var nextX = _worldPos.X + x * distance;
        if (CanStand(nextX, _worldPos.Y)) _worldPos.X = nextX;
        var nextY = _worldPos.Y + y * distance;
        if (CanStand(_worldPos.X, nextY)) _worldPos.Y = nextY;
    }

    /// <summary>
    /// 서버가 확정한 위치에서 다시 시작해, 아직 반영되지 않은 입력만 다시 적용한다.
    /// 차이가 눈에 띄지 않을 만큼 작으면 그대로 둔다 — 매 갱신마다 몇 픽셀씩 끌어당기면 그것이 떨림으로 보인다.
    /// </summary>
    private void Reconcile()
    {
        if (!_vision.HasServerState) return;
        _pendingInputs.RemoveAll(input => input.Sequence <= _vision.LastProcessedInputSequence);
        // 서버는 거절한 입력을 알려 주지 않고 ack 만 멈춘다. 대기 입력이 계속 쌓이면 서버 위치에 그것을 다시 얹어 화면이 앞서 가므로,
        // 상한을 넘으면 입력이 거절되고 있다고 보고 서버 위치로 되돌린다.
        if (_pendingInputs.Count > MaxPendingInputs) { _pendingInputs.Clear(); _worldPos = _vision.SelfPosition; return; }
        if (Vector2.DistanceSquared(_worldPos, _vision.SelfPosition) <= ReconcileToleranceSquared) return;

        _worldPos = _vision.SelfPosition;
        foreach (var input in _pendingInputs) ApplyInput(input.X, input.Y);
    }

    // ---- 재접속 ----------------------------------------------------------------------

    private void BeginReconnect(GameTime gameTime)
    {
        if (_reconnecting || _leaveTask is not null) return;
        var resumeToken = _onlineEntry.ResumeToken;
        if (string.IsNullOrEmpty(resumeToken) || Ctx.Online.GatewayPort == 0)
        {
            Ctx.Online.Reset();
            Ctx.Scenes.Change(new LoginScene(Ctx));
            return;
        }

        _reconnecting = true;
        _reconnectAttempt = 0;
        _nextReconnectAt = gameTime.TotalGameTime;
        // 서버가 캐릭터를 붙잡아 두는 시간을 넘기면 돌아갈 자리가 없다. 그때는 로그인부터 다시 한다.
        _reconnectDeadline = gameTime.TotalGameTime + TimeSpan.FromSeconds(ResumeGraceSeconds);
        _pendingInputs.Clear();
        _vision.Clear();
        _effects.Clear();
    }

    /// <summary>재접속을 계속할 수 있으면 false를 돌려 이번 프레임의 나머지 입력 처리를 건너뛴다.</summary>
    private bool UpdateReconnect(GameTime gameTime)
    {
        if (_reconnectTask is { IsCompleted: true })
        {
            var resumed = _reconnectTask.Status == TaskStatus.RanToCompletion && _reconnectTask.Result;
            _reconnectTask = null;
            if (resumed)
            {
                _reconnecting = false;
                _firstSnapshotDeadline = TimeSpan.Zero;
                return true;
            }
        }

        if (gameTime.TotalGameTime >= _reconnectDeadline)
        {
            Ctx.Gateway.Disconnect();
            Ctx.Online.Reset();
            Ctx.Scenes.Change(new LoginScene(Ctx));
            return false;
        }

        if (_reconnectTask is null && gameTime.TotalGameTime >= _nextReconnectAt)
        {
            _reconnectAttempt++;
            // 백오프. 서버가 아직 안 돌아왔는데 초당 몇 번씩 두드리면 복구를 방해한다.
            var backoff = TimeSpan.FromSeconds(Math.Min(8, 1 << Math.Min(3, _reconnectAttempt - 1)));
            _nextReconnectAt = gameTime.TotalGameTime + backoff;
            _reconnectTask = TryResumeAsync();
        }
        return false;
    }

    private async Task<bool> TryResumeAsync()
    {
        try
        {
            await Ctx.Gateway.ConnectAsync(Ctx.Online.GatewayHost, Ctx.Online.GatewayPort, CancellationToken.None);
            var resumed = await Ctx.Gateway.ResumeAsync(Ctx.Online.AccountId, _onlineEntry.ResumeToken, CancellationToken.None);
            if (resumed.Result != 0) return false;
            // 재개가 받아들여지면 Gateway가 이어서 입장 응답을 보낸다. 캐릭터는 그동안 월드에 남아 있었다.
            var entry = await Ctx.Gateway.WaitForFieldEntryAsync(CancellationToken.None);
            return entry.Result == 0 && entry.CharacterId == _onlineEntry.CharacterId;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // NPC를 클릭하면 스킬 대상으로 지정하고 기본 공격도 함께 보낸다.
    private void TryAttackNpcAt(Point mouse, Vector2 camera, GameTime gameTime)
    {
        foreach (var npc in _vision.Npcs.Values)
        {
            if (!NpcScreenRect(npc, camera).Contains(mouse)) continue;
            _targetNpcId = npc.NpcId;
            _nextAttackAllowed = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(500);
            _ = SendAttackAsync(npc.NpcId);
            return;
        }
    }

    private void UpdateSkillKeys(KeyboardState keyboard, GameTime gameTime)
    {
        for (var index = 0; index < _skillKeyDown.Length; index++)
        {
            var down = keyboard.IsKeyDown(Keys.D1 + index);
            if (down && !_skillKeyDown[index] && index < _skills.Length) UseSkill(_skills[index], gameTime);
            _skillKeyDown[index] = down;
        }
    }

    private void UseSkill(SkillData skill, GameTime gameTime)
    {
        if (_dead)
        {
            ShowSkillMessage("죽어 있는 동안에는 스킬을 쓸 수 없습니다.", gameTime);
            return;
        }
        if (Remaining(skill, gameTime) > TimeSpan.Zero)
        {
            ShowSkillMessage($"{skill.Name}은(는) 아직 준비되지 않았습니다.", gameTime);
            return;
        }

        long targetNpcId = 0;
        if ((SkillTarget)skill.Target == SkillTarget.Enemy)
        {
            targetNpcId = ResolveTargetNpcId(skill);
            if (targetNpcId == 0)
            {
                ShowSkillMessage($"{skill.Name}의 사거리 안에 대상이 없습니다.", gameTime);
                return;
            }
            _targetNpcId = targetNpcId;
        }

        _ = SendUseSkillAsync(skill.SkillId, targetNpcId);
    }

    /// <summary>지정한 대상이 사거리 안이면 그대로 쓰고, 아니면 사거리 안에서 가장 가까운 NPC를 고른다.</summary>
    private long ResolveTargetNpcId(SkillData skill)
    {
        if (_vision.Npcs.TryGetValue(_targetNpcId, out var current) && InRange(current, skill)) return current.NpcId;
        return _vision.Npcs.Values.Where(npc => InRange(npc, skill))
            .OrderBy(npc => Vector2.DistanceSquared(npc.Position, _worldPos))
            .Select(npc => npc.NpcId).FirstOrDefault();
    }

    private bool InRange(OnlineNpcView npc, SkillData skill)
        => Vector2.DistanceSquared(npc.Position, _worldPos) <= skill.Range * skill.Range;

    private TimeSpan Remaining(SkillData skill, GameTime gameTime)
        => _skillReadyAt.TryGetValue(skill.SkillId, out var readyAt) && readyAt > gameTime.TotalGameTime
            ? readyAt - gameTime.TotalGameTime : TimeSpan.Zero;

    private void ShowSkillMessage(string message, GameTime gameTime)
    {
        _skillMessage = message;
        _skillMessageUntil = gameTime.TotalGameTime + TimeSpan.FromSeconds(2.5);
    }

    // 서버가 승인한 시전만 쿨다운을 시작한다. 쿨다운의 원본은 언제나 서버다.
    private void ApplySkillUsed(SkillUsed used, GameTime gameTime)
    {
        if (used.Result == (short)SkillUseResult.None && _vision.Players.TryGetValue(used.CharacterId, out var caster))
        {
            caster.PlaySkill(used.SkillId);
            var from = used.CharacterId == _onlineEntry.CharacterId ? _worldPos : caster.Position;
            var target = _vision.Npcs.TryGetValue(used.TargetNpcId, out var npc) ? npc.Position : from;
            _effects.Skill(Ctx, used.SkillId, from, target, (float)gameTime.TotalGameTime.TotalSeconds);
        }
        if (used.CharacterId != _onlineEntry.CharacterId) return;

        var skill = _skills.FirstOrDefault(value => value.SkillId == used.SkillId);
        var name = skill?.Name ?? $"스킬 {used.SkillId}";
        if ((SkillUseResult)used.Result != SkillUseResult.None)
        {
            ShowSkillMessage($"{name} 실패 - {FailureText((SkillUseResult)used.Result)}", gameTime);
            return;
        }

        _skillReadyAt[used.SkillId] = gameTime.TotalGameTime + TimeSpan.FromMilliseconds(used.CooldownMs);
        ShowSkillMessage(skill is null ? name : SuccessText(skill, used.Amount), gameTime);
    }

    private static string SuccessText(SkillData skill, int amount) => (SkillKind)skill.Kind switch
    {
        SkillKind.Damage => $"{skill.Name} 적중   피해 {amount}",
        SkillKind.Heal => $"{skill.Name}   HP {amount} 회복",
        _ => $"{skill.Name} 적용   +{amount}%",
    };

    private static string FailureText(SkillUseResult result) => result switch
    {
        SkillUseResult.Cooling => "재사용 대기 중",
        SkillUseResult.NoTarget => "대상 없음",
        SkillUseResult.OutOfRange => "사거리 밖",
        SkillUseResult.NotLearned => "사용할 수 없는 스킬",
        SkillUseResult.UnknownSkill => "알 수 없는 스킬",
        _ => "실패",
    };

    private async Task RequestSkillListAsync()
    {
        try { await Ctx.Gateway.RequestSkillListAsync(CancellationToken.None); }
        catch (Exception) { }
    }

    private async Task RequestReviveAsync()
    {
        try { await Ctx.Gateway.RequestReviveAsync(CancellationToken.None); }
        catch (Exception) { }
    }

    private async Task SendUseSkillAsync(int skillId, long targetNpcId)
    {
        try { await Ctx.Gateway.UseSkillAsync(skillId, targetNpcId, CancellationToken.None); }
        catch (Exception) { }
    }

    private async Task SendAttackAsync(long npcId)
    {
        try { await Ctx.Gateway.SendAttackNpcAsync(npcId, CancellationToken.None); }
        catch (Exception) { }
    }

    private static Rectangle NpcScreenRect(OnlineNpcView npc, Vector2 camera)
    {
        var position = npc.Position - camera;
        return new Rectangle((int)position.X - 16, (int)position.Y - 32, 32, 32);
    }

    private void OpenOnlineEquipment()
    {
        _showOnlineEquipment = true;
        _inventoryPage = 0;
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
            _inventoryPage = 0;
            return;
        }
        if (_equipmentState is null || _equipmentSending) return;
        if (Ui.Clicked(Ctx, InventoryPrev)) { _inventoryPage = Math.Max(0, _inventoryPage - 1); return; }
        if (Ui.Clicked(Ctx, InventoryNext)) { _inventoryPage = Math.Min(Math.Max(0, (FilteredItemCount() - 1) / 30), _inventoryPage + 1); return; }

        var items = ItemsInSelectedCategory();
        for (var index = 0; index < items.Length; index++)
        {
            if (!Ui.Clicked(Ctx, ItemCellRect(index))) continue;
            var item = items[index];
            // 재료는 장착할 수 없다. 클릭하면 버린다 — 인벤토리 칸을 비우는 유일한 수단이다.
            if (item.Slot == EquipmentItemData.NoSlot) { StartDiscard(item.CharacterItemId); return; }
            var equipped = _equipmentState.Equipped.Single(value => value.Slot == item.Slot);
            var nextItemId = equipped.CharacterItemId == item.CharacterItemId ? 0 : item.CharacterItemId;
            StartEquipmentChange(item.Slot, nextItemId, equipped.Version);
            return;
        }
    }

    private EquipmentItemData[] ItemsInSelectedCategory()
        => _equipmentState is null ? []
            : _equipmentState.Items.Where(item => _selectedCategory == ItemCategory.All || CategoryOf(item) == _selectedCategory)
                .OrderBy(item => item.Slot).ThenBy(item => item.ResourceVariant).ThenBy(item => item.Code).Skip(_inventoryPage * 30).Take(30).ToArray();

    private static ItemCategory CategoryOf(EquipmentItemData item)
        => item.Slot == EquipmentItemData.NoSlot ? ItemCategory.Material : GameInfo.CategoryOf((EquipSlot)item.Slot);

    private void StartDiscard(long characterItemId)
    {
        _equipmentMessage = "아이템을 버리는 중입니다.";
        _ = DiscardItemAsync(Guid.NewGuid().ToString("N"), characterItemId);
    }

    private async Task DiscardItemAsync(string commandId, long characterItemId)
    {
        try { await Ctx.Gateway.DiscardItemAsync(commandId, characterItemId, CancellationToken.None); }
        catch (Exception exception) { _equipmentMessage = exception.Message; }
    }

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
            var tab = CategoryTabButton(tabIndex);
            Ui.DrawButton(Ctx, tab, "", selected: category == _selectedCategory);
            Ctx.Assets.Draw(Ctx.SpriteBatch, "icon_tab_" + category.ToString().ToLowerInvariant(), new Rectangle(tab.X + 4, tab.Y + 6, 24, 24));
            Ui.TextCentered(Ctx, GameInfo.Name(category), new Rectangle(tab.X + 28, tab.Y, tab.Width - 30, tab.Height), Color.White);
        }

        var items = ItemsInSelectedCategory();
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var equipped = _equipmentState.Equipped.Any(value => value.Slot == item.Slot && value.CharacterItemId == item.CharacterItemId);
            DrawItemCell(ItemCellRect(index), item, equipped);
        }
        if (items.Length == 0)
            Ui.Text(Ctx, "이 분류에 아이템이 없습니다.", new Vector2(690, 210), new Color(160, 160, 170));

        Ui.DrawButton(Ctx, InventoryPrev, "이전");
        Ui.DrawButton(Ctx, InventoryNext, "다음");
        Ui.DrawButton(Ctx, EquipmentCloseButton, "닫기");
    }

    private void DrawItemCell(Rectangle cell, EquipmentItemData item, bool equipped)
    {
        Ui.FillRect(Ctx, cell, equipped ? new Color(55, 75, 60) : new Color(40, 40, 54));
        Ui.NineSlice(Ctx, $"ui_rarity_frame_{Math.Clamp((int)item.Rarity, 1, 5)}", cell);
        string key = $"icon_item_{item.Code}";
        if (Ctx.Assets.Contains(key)) Ctx.Assets.Draw(Ctx.SpriteBatch, key, new Rectangle(cell.Center.X - 28, cell.Y + 5, 56, 56));
        var material = item.Slot == EquipmentItemData.NoSlot;
        if (material)
        {
            Ui.TextCentered(Ctx, item.Name, new Rectangle(cell.X, cell.Y + 57, cell.Width, 20), new Color(220, 210, 180));
            Ui.TextCentered(Ctx, "클릭하면 버림", new Rectangle(cell.X, cell.Bottom - 22, cell.Width, 20), new Color(160, 160, 170));
        }
        else
        {
            if (!Ctx.Assets.Contains(key)) Ctx.Assets.Draw(Ctx.SpriteBatch, GameInfo.TexturePrefix((EquipSlot)item.Slot) + "_" + item.ResourceVariant,
                new Rectangle(cell.X + 8, cell.Y + 8, cell.Width - 16, cell.Height - 32));
            Ui.TextCentered(Ctx, GameInfo.Name((EquipSlot)item.Slot), new Rectangle(cell.X, cell.Bottom - 22, cell.Width, 20), new Color(210, 210, 220));
        }
        if (item.EnhanceLevel > 0)
            Ui.Text(Ctx, $"+{item.EnhanceLevel}", new Vector2(cell.X + 4, cell.Y + 4), new Color(255, 220, 120));
        // 스택 가능한 아이템만 수량을 보여 준다. 나머지는 항상 1이라 표시가 의미 없다.
        if (item.MaxStack > 1)
            Ui.Text(Ctx, $"x{item.Quantity}", new Vector2(cell.X + cell.Width - 44, cell.Y + 4), new Color(255, 255, 200));
    }

    private void ReceiveOnlineEvents(GameTime gameTime)
    {
        while (Ctx.Gateway.TryDequeueEvent(out var networkEvent))
        {
            if (HandleServiceEvent(networkEvent)) continue;
            if (networkEvent.Type == GatewayEventType.EntityEnter && networkEvent.Enter is not null)
            {
                if (networkEvent.Enter.MapId != _mapId) continue;
                if (networkEvent.Enter.MapDataVersion != MapCatalog.MapDataVersion)
                {
                    // 서버와 지형 자료가 다르면 같은 맵으로 볼 수 없다. 조용히 비워 두지 않고 이유를 화면에 알린다.
                    _channelMessage = "서버와 맵 자료 버전이 달라 다른 캐릭터를 표시할 수 없습니다.";
                    _channelMessageUntil = _elapsed + TimeSpan.FromSeconds(10);
                    continue;
                }
                if (_vision.IsStale(networkEvent.Enter.RouteEpoch, networkEvent.Enter.ServerTick)) continue;
                foreach (var npc in networkEvent.Enter.Npcs)
                    if (!_vision.Npcs.ContainsKey(npc.NpcId))
                        _effects.Play(Ctx, "fx_spawn", new Vector2(WorldCoordinate.Decode(npc.X), WorldCoordinate.Decode(npc.Y)), (float)_elapsed.TotalSeconds);
                _vision.Apply(networkEvent.Enter);
                if (_vision.Players.TryGetValue(_onlineEntry.CharacterId, out var entered))
                    _character.ApplyAppearance(entered.Appearance);
            }
            else if (networkEvent.Type == GatewayEventType.EntityLeave && networkEvent.Leave is not null)
            {
                if (networkEvent.Leave.MapId != _mapId) continue;
                _vision.Apply(networkEvent.Leave);
            }
            else if (networkEvent.Type == GatewayEventType.EntityDelta && networkEvent.Delta is not null)
            {
                if (networkEvent.Delta.MapId != _mapId) continue;
                if (_vision.IsStale(networkEvent.Delta.RouteEpoch, networkEvent.Delta.ServerTick)) continue;
                ObserveHealth(networkEvent.Delta, (float)gameTime.TotalGameTime.TotalSeconds);
                _vision.Apply(networkEvent.Delta);
                if (networkEvent.Delta.SelfMoveSpeed > 0f) _moveSpeed = networkEvent.Delta.SelfMoveSpeed;
                Reconcile();
            }
            else if (networkEvent.Type == GatewayEventType.Disconnected)
            {
                // 예전에는 이 이벤트를 받고도 버렸다. 이제는 재개 토큰으로 이어 붙이기를 시도한다.
                BeginReconnect(gameTime);
            }
            else if (networkEvent.Type == GatewayEventType.MapChanged && networkEvent.MapChanged is not null)
            {
                _mapId = networkEvent.MapChanged.MapId;
                if (networkEvent.MapChanged.ChannelId > 0) _channelId = networkEvent.MapChanged.ChannelId;
                _map = MapFor(_mapId);
                _service = null;
                _vision.Reset(_mapId, networkEvent.MapChanged.RouteEpoch);
                _effects.Clear();
                _pendingInputs.Clear();
                _worldPos = new Vector2(networkEvent.MapChanged.SpawnX, networkEvent.MapChanged.SpawnY);
            }
            else if (networkEvent.Type == GatewayEventType.ChannelChanged && networkEvent.ChannelChanged is not null)
            {
                // 성공이면 뒤이어 오는 MapChanged가 실제 도착지다. 여기서는 안내만 바꾼다.
                _channelMessage = networkEvent.ChannelChanged.Result == 0
                    ? $"{networkEvent.ChannelChanged.ChannelId}채널로 이동했습니다."
                    : $"채널을 바꾸지 못했습니다. ({(ChannelChangeResult)networkEvent.ChannelChanged.Result})";
                _channelMessageUntil = _elapsed + TimeSpan.FromSeconds(4);
            }
            else if (networkEvent.Type == GatewayEventType.EquipmentInventory && networkEvent.EquipmentInventory is not null)
            {
                if (networkEvent.EquipmentInventory.Result == 0)
                {
                    _equipmentState = networkEvent.EquipmentInventory.State;
                    _inventoryPage = Math.Min(_inventoryPage, Math.Max(0, (FilteredItemCount() - 1) / 30));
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
            else if (networkEvent.Type == GatewayEventType.SkillList && networkEvent.SkillList is not null)
            {
                _skills = networkEvent.SkillList.Result == 0 ? networkEvent.SkillList.Skills.Take(MaxSkillSlots).ToArray() : [];
                if (_skills.Length == 0) _skillMessage = "사용할 수 있는 스킬이 없습니다.";
            }
            else if (networkEvent.Type == GatewayEventType.SkillUsed && networkEvent.SkillUsed is not null)
            {
                ApplySkillUsed(networkEvent.SkillUsed, gameTime);
            }
            else if (networkEvent.Type == GatewayEventType.AppearanceChanged && networkEvent.AppearanceChanged is not null)
            {
                var changed = networkEvent.AppearanceChanged;
                if (changed.CharacterId == _onlineEntry.CharacterId) _character.ApplyAppearance(changed.Appearance);
                if (_vision.Players.TryGetValue(changed.CharacterId, out var display)) display.ApplyAppearance(changed.Appearance);
            }
            else if (networkEvent.Type == GatewayEventType.CharacterProgress && networkEvent.Progress is not null)
            {
                if (_progress is not null && networkEvent.Progress.Level > _progress.Level)
                    _effects.Play(Ctx, "fx_level_up", _worldPos, (float)_elapsed.TotalSeconds);
                _progress = networkEvent.Progress;
            }
            else if (networkEvent.Type == GatewayEventType.PlayerDied && networkEvent.PlayerDied is not null
                     && networkEvent.PlayerDied.CharacterId == _onlineEntry.CharacterId)
            {
                _dead = true;
                _effects.Play(Ctx, "fx_death", _worldPos, (float)_elapsed.TotalSeconds);
                _reviveAllowedAt = _elapsed + TimeSpan.FromMilliseconds(networkEvent.PlayerDied.ReviveWaitMs);
                ShowSkillMessage("사망했습니다. R 키로 부활합니다.", gameTime);
            }
            else if (networkEvent.Type == GatewayEventType.PlayerRevived && networkEvent.PlayerRevived is not null
                     && networkEvent.PlayerRevived.CharacterId == _onlineEntry.CharacterId)
            {
                var revived = networkEvent.PlayerRevived;
                if (revived.Result == (short)ReviveResult.None)
                {
                    _dead = false;
                    _worldPos = new Vector2(revived.X, revived.Y);
                    _effects.Play(Ctx, "fx_revive", _worldPos, (float)_elapsed.TotalSeconds);
                    ShowSkillMessage("부활했습니다.", gameTime);
                }
                else if (revived.Result == (short)ReviveResult.TooEarly) ShowSkillMessage("아직 부활할 수 없습니다.", gameTime);
            }
            else if (networkEvent.Type == GatewayEventType.NpcKilled && networkEvent.NpcKilled is not null)
            {
                var killed = networkEvent.NpcKilled;
                if (_vision.Npcs.TryGetValue(killed.NpcId, out var victim) && NpcRenderer.Key(victim, "death") is { } deathKey)
                    _effects.Play(Ctx, deathKey, victim.Position, (float)_elapsed.TotalSeconds);
                _vision.Npcs.Remove(killed.NpcId);
                if (killed.KillerCharacterId != _onlineEntry.CharacterId) continue;
                if (_targetNpcId == killed.NpcId) _targetNpcId = 0;
                ShowSkillMessage(killed.InventoryFull
                    ? $"처치! EXP +{killed.Exp}, 골드 +{killed.Gold} (인벤토리가 가득 차 아이템을 놓쳤습니다)"
                    : $"처치! EXP +{killed.Exp}, 골드 +{killed.Gold}{(killed.ItemCodes.Length == 0 ? string.Empty : $", 아이템 {killed.ItemCodes.Length}개")}", gameTime);
            }
            else if (networkEvent.Type == GatewayEventType.ItemDiscarded && networkEvent.ItemDiscarded is not null)
            {
                _equipmentState = networkEvent.ItemDiscarded.State;
                _equipmentMessage = networkEvent.ItemDiscarded.Result == 0 ? "아이템을 버렸습니다." : $"아이템을 버리지 못했습니다. ({networkEvent.ItemDiscarded.Result})";
            }
            else if (networkEvent.Type == GatewayEventType.EconomyRolledBack && networkEvent.RolledBack is not null)
            {
                // 서버가 먼저 보여 준 결과를 DB가 받아들이지 않았다. 바로 뒤에 되돌린 상태창·가방이 따라온다.
                var what = (EconomyRollbackKind)networkEvent.RolledBack.Kind switch
                {
                    EconomyRollbackKind.KillReward => "처치 보상",
                    EconomyRollbackKind.Equipment => "장비 변경",
                    EconomyRollbackKind.Discard => "아이템 버리기",
                    _ => "상점 거래",
                };
                ShowSkillMessage($"{what}이(가) 저장되지 않아 되돌렸습니다. ({networkEvent.RolledBack.Result})", gameTime);
            }
        }
    }

    private void ObserveHealth(EntityDelta delta, float now)
    {
        foreach (var update in delta.Npcs)
            if (update.State is { } state && _vision.Npcs.TryGetValue(update.NpcId, out var npc))
            {
                _effects.Number(npc.Position, state.Hp - npc.Hp, now);
                if (state.Hp < npc.Hp) _effects.Play(Ctx, "fx_hit_spark", npc.Position, now);
            }
        foreach (var update in delta.Players)
            if (update.State is { } state && _vision.Players.TryGetValue(update.CharacterId, out var player))
                _effects.Number(update.CharacterId == _onlineEntry.CharacterId ? _worldPos : player.Position, state.Hp - player.Hp, now);
    }

    /// <summary>캐릭터를 화면 중앙에 두는 카메라. 맵 가장자리에서는 맵 안으로 클램프한다.</summary>
    private Vector2 CameraFor(Vector2 target)
    {
        float maxX = _map.PixelWidth - Ctx.ScreenWidth;
        float maxY = _map.PixelHeight - Ctx.ScreenHeight;
        return new Vector2(
            MathHelper.Clamp(target.X - Ctx.ScreenWidth / 2f, 0f, MathHelper.Max(0f, maxX)),
            MathHelper.Clamp(target.Y - Ctx.ScreenHeight / 2f, 0f, MathHelper.Max(0f, maxY)));
    }

    private const int SkillBarTop = 790;
    private Rectangle SkillSlotRect(int index)
    {
        const int width = 104, height = 96, gap = 8;
        var left = (Ctx.ScreenWidth - (_skills.Length * (width + gap) - gap)) / 2;
        return new Rectangle(left + index * (width + gap), SkillBarTop, width, height);
    }

    private static Rectangle EquipBtn => new(1360, 16, 100, 48);
    private static Rectangle BackBtn => new(1468, 16, 120, 48);
    private static Rectangle EquipmentPanel => new(300, 80, 1050, 740);
    private static Rectangle CategoryTabButton(int index) => new(690 + index * 104, 150, 100, 36);
    private static Rectangle ItemCellRect(int index) => new(690 + index % 6 * 106, 200 + index / 6 * 106, 96, 96);
    private static Rectangle EquipmentCloseButton => new(1110, 745, 180, 52);
}
