using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using SharedProtocol;
using SharedWorld;
using TestClient.Core;
using TestClient.Networking;

namespace TestClient.Scenes;

public sealed partial class FieldScene
{
    private TownService _service;
    private ShopEntry[] _shopEntries = [];
    private QuestEntry[] _quests = [];
    private bool _selling;
    private bool _previousInteract;
    private int _servicePage;
    private int _inventoryPage;
    private string _serviceMessage = string.Empty;
    private ShopCommandRequest _pendingShop;
    private QuestCommandRequest _pendingQuest;
    private TimeSpan _serviceSentAt;
    private const int ServicePageSize = 7;
    private bool ServicePending => _pendingShop is not null || _pendingQuest is not null;
    private static Rectangle ServicePanel => new(280, 140, 1060, 660);
    private static Rectangle ServiceClose => new(1190, 735, 120, 42);
    private static Rectangle ServicePrev => new(310, 735, 100, 42);
    private static Rectangle ServiceNext => new(420, 735, 100, 42);
    private static Rectangle ServiceRetry => new(950, 735, 220, 42);
    private static Rectangle ServiceMode => new(1130, 215, 180, 38);
    private static Rectangle ServiceAction(int index) => new(1140, 285 + index * 54, 160, 42);
    private static Rectangle InventoryPrev => new(690, 745, 110, 45);
    private static Rectangle InventoryNext => new(810, 745, 110, 45);

    private int FilteredItemCount() => _equipmentState?.Items.Count(item =>
        _selectedCategory == Model.ItemCategory.All || CategoryOf(item) == _selectedCategory) ?? 0;

    private void ResetServices()
    {
        _service = null;
        _shopEntries = [];
        _quests = [];
        _pendingShop = null;
        _pendingQuest = null;
        _serviceMessage = string.Empty;
        _servicePage = _inventoryPage = 0;
    }

    private bool UpdateServices(KeyboardState keyboard)
    {
        bool interact = keyboard.IsKeyDown(Keys.E);
        bool pressed = interact && !_previousInteract;
        _previousInteract = interact;
        if (_dead || _reconnecting || _leaveTask is not null) { _service = null; return false; }
        if (_showOnlineEquipment) return false;
        if (_service is null)
        {
            var nearest = _map.Services.Where(npc => npc.InRange(_worldPos.X, _worldPos.Y))
                .OrderBy(npc => Vector2.DistanceSquared(_worldPos, new Vector2(npc.X, npc.Y))).FirstOrDefault();
            if (pressed && nearest is not null) OpenService(nearest);
            else if (Ctx.Input.LeftClicked)
            {
                var camera = CameraFor(_worldPos);
                var clicked = _map.Services.FirstOrDefault(npc => ServiceBody(npc, camera).Contains(Ctx.Input.MousePosition));
                if (clicked is not null && clicked.InRange(_worldPos.X, _worldPos.Y)) OpenService(clicked);
            }
            return _service is not null;
        }
        if (!_service.InRange(_worldPos.X, _worldPos.Y)) { _service = null; return false; }
        if (Ui.Clicked(Ctx, ServiceClose)) { _service = null; return true; }
        if (ServicePending)
        {
            if (_elapsed - _serviceSentAt >= TimeSpan.FromSeconds(5) && Ui.Clicked(Ctx, ServiceRetry))
                _ = SendPendingServiceAsync();
            return true;
        }
        if (!_isOnline) return true;
        if (Ui.Clicked(Ctx, ServicePrev)) _servicePage = Math.Max(0, _servicePage - 1);
        if (Ui.Clicked(Ctx, ServiceNext)) _servicePage = Math.Min(Math.Max(0, (ServiceRowCount() - 1) / ServicePageSize), _servicePage + 1);
        if (!_service.GivesQuests && Ui.Clicked(Ctx, ServiceMode)) { _selling = !_selling; _servicePage = 0; }
        for (int index = 0; index < ServicePageSize; index++)
        {
            if (!Ui.Clicked(Ctx, ServiceAction(index))) continue;
            int row = _servicePage * ServicePageSize + index;
            if (_service.GivesQuests)
            {
                var quest = _quests.ElementAtOrDefault(row);
                if (quest is null || quest.Status is not (-1 or 1)) break;
                _pendingQuest = new QuestCommandRequest
                {
                    CommandId = Guid.NewGuid().ToString("N"), ServiceId = _service.Id, QuestId = quest.QuestId,
                    Command = (byte)(quest.Status == -1 ? QuestCommand.Accept : QuestCommand.Complete),
                };
            }
            else if (_selling)
            {
                var item = SellableItems().ElementAtOrDefault(row);
                if (item is null) break;
                _pendingShop = new ShopCommandRequest
                {
                    CommandId = Guid.NewGuid().ToString("N"), ServiceId = _service.Id,
                    Command = (byte)ShopCommand.Sell, CharacterItemId = item.CharacterItemId, Quantity = item.Quantity,
                };
            }
            else
            {
                var entry = _shopEntries.Where(entry => entry.CanBuy).ElementAtOrDefault(row);
                if (entry is null) break;
                _pendingShop = new ShopCommandRequest
                {
                    CommandId = Guid.NewGuid().ToString("N"), ServiceId = _service.Id,
                    Command = (byte)ShopCommand.Buy, ItemCode = entry.Code, Quantity = 1,
                };
            }
            _ = SendPendingServiceAsync();
            break;
        }
        return true;
    }

    private void OpenService(TownService service)
    {
        _service = service;
        _servicePage = 0;
        _selling = false;
        _serviceMessage = _isOnline ? "목록을 불러오는 중이다." : "오프라인에서는 대화만 가능하다. 거래와 의뢰는 온라인에서 진행한다.";
        if (!_isOnline || ServicePending) return;
        if (service.GivesQuests) { _quests = []; _ = RequestQuestsAsync(); }
        else { _shopEntries = []; _ = RequestShopListAsync(service.Id); _ = RequestEquipmentAsync(); }
    }

    private async Task RequestShopListAsync(int serviceId)
    {
        try
        {
            await Ctx.Gateway.SendShopAsync(new ShopCommandRequest
            {
                CommandId = Guid.NewGuid().ToString("N"), Command = (byte)ShopCommand.List, ServiceId = serviceId, Quantity = 1,
            }, CancellationToken.None);
        }
        catch (Exception) { _serviceMessage = "상점 조회에 실패했다. 창을 닫고 다시 열어 재조회한다."; }
    }

    private async Task RequestQuestsAsync()
    {
        try { await Ctx.Gateway.SendQuestAsync(new QuestCommandRequest { Command = (byte)QuestCommand.List }, CancellationToken.None); }
        catch (Exception) { _serviceMessage = "의뢰 조회에 실패했다. 창을 닫고 다시 열어 재조회한다."; }
    }

    private async Task SendPendingServiceAsync()
    {
        _serviceSentAt = _elapsed;
        _serviceMessage = "서버 처리 결과를 기다리는 중이다.";
        try
        {
            if (_pendingShop is not null) await Ctx.Gateway.SendShopAsync(_pendingShop, CancellationToken.None);
            else if (_pendingQuest is not null) await Ctx.Gateway.SendQuestAsync(_pendingQuest, CancellationToken.None);
        }
        catch (Exception) { _serviceMessage = "결과가 불확실하다. 같은 요청 재확인으로 중복 거래를 방지한다."; }
    }

    private bool HandleServiceEvent(GatewayEvent received)
    {
        if (received.Shop is { } shop)
        {
            if (shop.Command == (byte)ShopCommand.List)
            {
                if (_service?.Id == shop.ServiceId)
                {
                    _shopEntries = shop.Result == 0 ? shop.Entries : [];
                    _serviceMessage = shop.Result == 0 ? "구매는 1개씩, 판매는 선택한 스택 전체다." : ShopMessage(shop.Result);
                }
            }
            else if (_pendingShop?.CommandId == shop.CommandId)
            {
                if (!ShopOutcomeUnknown(shop.Result)) _pendingShop = null;
                _serviceMessage = shop.Result == 0 ? $"거래 완료. 보유 골드 {shop.Gold:N0}" : ShopMessage(shop.Result);
                if (shop.Result == 0 && _equipmentState is not null) _equipmentState.Gold = shop.Gold;
            }
            return true;
        }
        if (received.Quests is { } list)
        {
            _quests = list.Result == 0 ? list.Quests : [];
            if (_service?.GivesQuests == true) _serviceMessage = list.Result == 0
                ? "의뢰를 수락한 뒤 처치해야 진행도가 오른다. 보상은 캐릭터당 1회다."
                : QuestMessage(list.Result);
            return true;
        }
        if (received.Quest is { } result)
        {
            if (_pendingQuest?.CommandId == result.CommandId)
            {
                if ((QuestResult)result.Result != QuestResult.Unavailable) _pendingQuest = null;
                _serviceMessage = result.Result == 0 ? "의뢰 처리가 완료되었다." : QuestMessage(result.Result);
                if (result.Result == 0) _ = RequestQuestsAsync();
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// 결과를 모르는 응답이면 같은 CommandId로 재확인해야 하므로 대기 중인 요청을 지우지 않는다. 새 CommandId로 다시 사면 이중 구매다.
    /// 상점이 돌려주는 확정 결과만 끝난 것으로 보고, 그 밖의 번호(Unavailable, 상점이 보낼 리 없는 번호)는 끝난 실패로 단정하지 않는다.
    /// </summary>
    private static bool ShopOutcomeUnknown(short result) => (EconomyResult)result is not (
        EconomyResult.None or EconomyResult.InvalidRequest or EconomyResult.NotFound or EconomyResult.NotEnoughGold
        or EconomyResult.InventoryFull or EconomyResult.NotTradable or EconomyResult.Equipped
        or EconomyResult.RequestConflict or EconomyResult.GoldLimit);

    private static string ShopMessage(short result) => (EconomyResult)result switch
    {
        EconomyResult.InvalidRequest => "NPC에게 가까이 다가간 뒤 다시 시도한다.",
        EconomyResult.NotEnoughGold => "골드가 부족하다.",
        EconomyResult.InventoryFull => "가방에 빈 칸이 필요하다.",
        EconomyResult.NotTradable => "이 NPC가 판매하지 않거나 거래 불가능한 아이템이다.",
        EconomyResult.Equipped => "장착한 아이템은 먼저 해제해야 한다.",
        EconomyResult.Unavailable => "결과 확인이 지연되고 있다. 같은 요청으로 재확인한다.",
        EconomyResult.RequestConflict => "요청이 충돌했다. 인벤토리를 다시 확인한다.",
        EconomyResult.GoldLimit => "보유할 수 있는 골드의 한계를 넘는다.",
        EconomyResult.NotFound => "아이템을 찾을 수 없다. 목록을 다시 확인한다.",
        _ => "결과를 알 수 없다. 같은 요청으로 재확인한다.",
    };

    private static string QuestMessage(short result) => (QuestResult)result switch
    {
        QuestResult.InvalidRequest => "조사관에게 가까이 다가간 뒤 다시 시도한다.",
        QuestResult.AlreadyAccepted => "이미 수락했거나 보상을 받은 의뢰다.",
        QuestResult.LevelTooLow => "의뢰의 요구 레벨에 도달하지 못했다.",
        QuestResult.NotCompletable => "아직 목표를 채우지 못했거나 이미 보상을 받았다.",
        QuestResult.InventoryFull => "가방 한 칸을 비우면 보상을 받을 수 있다.",
        QuestResult.Unavailable => "결과 확인이 지연되고 있다. 같은 요청으로 재확인한다.",
        QuestResult.RequestConflict => "요청이 충돌했다. 의뢰 목록을 다시 확인한다.",
        _ => "의뢰를 찾을 수 없다. 목록을 다시 확인한다.",
    };

    private EquipmentItemData[] SellableItems() => _equipmentState is null ? [] : _equipmentState.Items
        .Where(item => _shopEntries.Any(entry => entry.Code == item.Code)
            && !_equipmentState.Equipped.Any(slot => slot.CharacterItemId == item.CharacterItemId))
        .OrderBy(item => item.Code).ThenBy(item => item.CharacterItemId).ToArray();

    private int ServiceRowCount() => _service.GivesQuests ? _quests.Length
        : _selling ? SellableItems().Length : _shopEntries.Count(entry => entry.CanBuy);

    private static Rectangle ServiceBody(TownService npc, Vector2 camera)
        => new((int)(npc.X - camera.X) - 32, (int)(npc.Y - camera.Y) - 96, 64, 96);

    private void DrawServiceNpc(TownService npc, Vector2 camera)
    {
        var body = ServiceBody(npc, camera);
        Ctx.Assets.Draw(Ctx.SpriteBatch, npc.Visual, body);
        Ui.TextCentered(Ctx, npc.Name, new Rectangle(body.X - 90, body.Y - 26, 244, 24), new Color(255, 220, 140));
        if (npc.GivesQuests)
        {
            string key = _quests.Any(quest => quest.Status == 1) ? "icon_mark_quest_complete" : "icon_mark_quest_available";
            Ctx.Assets.Draw(Ctx.SpriteBatch, key, new Rectangle(body.Center.X - 14, body.Y - 59, 28, 28));
        }
        if (npc.InRange(_worldPos.X, _worldPos.Y))
            Ui.TextCentered(Ctx, "[E] 대화", new Rectangle(body.X - 25, body.Bottom + 4, 114, 22), Color.White);
    }

    private string ServiceItemIcon(int code, string type, int image)
        => Ctx.Assets.Contains($"icon_item_{code}") ? $"icon_item_{code}"
            : (type is "Accessory" or "Gem" ? "icon_" : "") + type.ToLowerInvariant() + "_" + image;

    private void DrawServices()
    {
        if (_service is null) return;
        Ui.FillRect(Ctx, ServicePanel, new Color(24, 28, 38));
        Ui.NineSlice(Ctx, "ui_panel", ServicePanel, drawCenter: false);
        Ui.Text(Ctx, _service.Name, new Vector2(312, 165), new Color(255, 219, 132));
        Ui.Text(Ctx, _service.Dialogue, new Vector2(312, 195), Color.White);
        Ui.Text(Ctx, $"골드 {_progress?.Gold ?? _equipmentState?.Gold ?? 0:N0}   |   {_servicePage + 1} / {Math.Max(1, (ServiceRowCount() + ServicePageSize - 1) / ServicePageSize)} 페이지",
            new Vector2(312, 230), new Color(210, 192, 140));
        if (!_service.GivesQuests) Ui.DrawButton(Ctx, ServiceMode, _selling ? "구매 목록" : "스택 판매");
        if (_isOnline)
        {
            for (int index = 0; index < ServicePageSize; index++)
            {
                int row = _servicePage * ServicePageSize + index;
                int y = 285 + index * 54;
                if (_service.GivesQuests)
                {
                    var quest = _quests.ElementAtOrDefault(row);
                    if (quest is null) break;
                    Ui.Text(Ctx, $"Lv.{quest.RequiredLevel} {quest.Name}   {quest.Progress}/{quest.TargetCount}", new Vector2(322, y), Color.White);
                    Ui.Text(Ctx, $"경험치 {quest.RewardExp} · 골드 {quest.RewardGold} · {quest.RewardItemName}", new Vector2(322, y + 23), new Color(180, 196, 204));
                    string rewardIcon = ServiceItemIcon(quest.RewardItemCode, quest.RewardItemType, quest.RewardItemImage);
                    if (Ctx.Assets.Contains(rewardIcon)) Ctx.Assets.Draw(Ctx.SpriteBatch, rewardIcon, new Rectangle(1090, y, 40, 40));
                    Ui.DrawButton(Ctx, ServiceAction(index), quest.Status switch { -1 => "수락", 0 => "진행 중", 1 => "보상 받기", _ => "수령 완료" });
                }
                else
                {
                    EquipmentItemData item = _selling ? SellableItems().ElementAtOrDefault(row) : null;
                    var entry = _selling ? _shopEntries.FirstOrDefault(entry => entry.Code == item?.Code)
                        : _shopEntries.Where(entry => entry.CanBuy).ElementAtOrDefault(row);
                    if (entry is null) break;
                    string key = ServiceItemIcon(entry.Code, entry.Type, entry.ResourceVariant);
                    if (Ctx.Assets.Contains(key)) Ctx.Assets.Draw(Ctx.SpriteBatch, key, new Rectangle(316, y, 44, 44));
                    Ui.Text(Ctx, $"Lv.{entry.LimitLevel} {entry.Name}" + (_selling ? $" x{item.Quantity}" : ""), new Vector2(374, y), Color.White);
                    long price = _selling ? (long)entry.Price * item.Quantity / 2 : entry.Price;
                    Ui.Text(Ctx, $"공격 {entry.Attack} · 방어 {entry.Defence} · {price:N0} 골드", new Vector2(374, y + 23), new Color(224, 201, 146));
                    Ui.DrawButton(Ctx, ServiceAction(index), _selling ? "전량 판매" : "1개 구매");
                }
            }
        }
        Ui.Text(Ctx, _serviceMessage, new Vector2(312, 686), new Color(222, 206, 165));
        Ui.DrawButton(Ctx, ServicePrev, "이전");
        Ui.DrawButton(Ctx, ServiceNext, "다음");
        if (ServicePending && _elapsed - _serviceSentAt >= TimeSpan.FromSeconds(5))
            Ui.DrawButton(Ctx, ServiceRetry, "같은 요청 재확인");
        Ui.DrawButton(Ctx, ServiceClose, "닫기");
    }
}
