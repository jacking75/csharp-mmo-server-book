using SharedProtocol;
using SharedWorld;

// 서비스 거리 검증을 우회하지 않고 실제 MoveInput/권위 위치로 이동하는 종단 검사 도우미다.
sealed partial class GatewaySession
{
    public HashSet<int> SeenNpcTypes { get; } = [];

    public async Task CrossPortalAsync(sbyte dx, sbyte dy, int mapId)
    {
        var before = await WaitForAsync<EntityDelta>(PacketId.EntityDelta, _ => true);
        await MoveForAsync(before.LastProcessedInputSequence, dx, dy, TimeSpan.FromMilliseconds(300));
        await WaitForAsync<MapChanged>(PacketId.MapChanged, map => map.MapId == mapId);

        var after = await WaitForAsync<EntityDelta>(PacketId.EntityDelta, map => map.MapId == mapId);
        await MoveForAsync(after.LastProcessedInputSequence, 0, 0, TimeSpan.FromMilliseconds(100));
    }

    public async Task<(float X, float Y)> VisitServiceAsync(int id)
    {
        var state = await WaitForAsync<EntityDelta>(PacketId.EntityDelta, _ => true);
        var npc = TownService.Find(id) ?? throw new InvalidOperationException("Missing test service.");
        var origin = (state.SelfX, state.SelfY);
        if (!npc.InRange(state.SelfX, state.SelfY))
        {
            await MoveToPointAsync(npc.X, npc.Y);
        }

        return origin;
    }

    public async Task MoveToPointAsync(float x, float y)
    {
        var state = await WaitForAsync<EntityDelta>(PacketId.EntityDelta, _ => true);
        if (!MapCatalog.TryGet(state.MapId, out var map))
        {
            throw new InvalidOperationException("Unknown test map.");
        }

        var path = FindTilePath(map, state.SelfX, state.SelfY, x, y);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        uint sequence = state.LastProcessedInputSequence;
        foreach (var target in path)
        {
            while (Math.Abs(state.SelfX - target.X) > 15 || Math.Abs(state.SelfY - target.Y) > 15)
            {
                if (DateTimeOffset.UtcNow > deadline)
                {
                    throw new InvalidOperationException($"Service walk timed out at {state.SelfX},{state.SelfY} -> {x},{y}.");
                }

                // 한 번에 한 축으로만 짧게 걷고 멈춘 뒤, 서버가 그 멈춤까지 처리한 위치를 기준으로 다시 잰다.
                sbyte dx = (sbyte)(Math.Abs(target.X - state.SelfX) > 15 ? Math.Sign(target.X - state.SelfX) : 0);
                sbyte dy = dx == 0 ? (sbyte)Math.Sign(target.Y - state.SelfY) : (sbyte)0;
                await SendAsync(new MoveInput { Sequence = ++sequence, DirectionX = dx, DirectionY = dy }, PacketId.MoveInput);
                await Task.Delay(55);

                uint stopSequence = ++sequence;
                await SendAsync(new MoveInput { Sequence = stopSequence }, PacketId.MoveInput);
                state = await WaitForAsync<EntityDelta>(PacketId.EntityDelta, delta => delta.LastProcessedInputSequence >= stopSequence);
            }
        }
    }

    /// <summary>
    /// 지금 칸에서 목표 칸까지 걸을 수 있는 칸을 너비 우선으로 찾아 칸 중심 좌표 목록을 돌려준다.
    /// 포털 칸은 밟으면 맵이 바뀌므로 지나가지 않는다. 마지막 점은 목표 좌표 그대로다.
    /// </summary>
    private static List<(float X, float Y)> FindTilePath(MapDefinition map, float fromX, float fromY, float x, float y)
    {
        var start = ((int)(fromX / map.TileSize), (int)(fromY / map.TileSize));
        var goal = ((int)(x / map.TileSize), (int)(y / map.TileSize));
        var parent = new Dictionary<(int X, int Y), (int X, int Y)> { [start] = start };
        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var tile) && !parent.ContainsKey(goal))
        {
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                var next = (tile.X + dx, tile.Y + dy);
                if (!map.IsTileWalkable(next.Item1, next.Item2) || parent.ContainsKey(next)
                    || MapCatalog.TryGetPortal(map.MapId, (next.Item1 + .5f) * map.TileSize, (next.Item2 + .5f) * map.TileSize, out _))
                {
                    continue;
                }

                parent[next] = tile;
                queue.Enqueue(next);
            }
        }

        if (!parent.ContainsKey(goal))
        {
            throw new InvalidOperationException("No walkable path to test service.");
        }

        var path = new List<(float X, float Y)>();
        for (var cursor = goal; cursor != start; cursor = parent[cursor])
        {
            path.Add(((cursor.Item1 + .5f) * map.TileSize, (cursor.Item2 + .5f) * map.TileSize));
        }

        if (path.Count > 0)
        {
            path.Add(((start.Item1 + .5f) * map.TileSize, (start.Item2 + .5f) * map.TileSize));
        }

        path.Reverse();
        path.Add((x, y));
        return path;
    }

    public async Task<ShopCommandResponse> RequestShopAsync(ShopCommandRequest request)
    {
        await SendAsync(request, PacketId.ShopCommandRequest);
        return await WaitForAsync<ShopCommandResponse>(PacketId.ShopCommandResponse, response => response.CommandId == request.CommandId);
    }
}
