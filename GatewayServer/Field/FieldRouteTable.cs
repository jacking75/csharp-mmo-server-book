using System;
using System.Collections.Generic;
using System.Linq;

namespace GatewayServer.Field;

public sealed class FieldRouteTable
{
    private readonly IReadOnlyDictionary<int, FieldRouteOptions> _routes;
    public FieldRouteTable(Microsoft.Extensions.Options.IOptions<GatewayOptions> options)
    {
        var configured = options.Value.FieldRoutes;
        if (configured.Count == 0)
            configured = [new FieldRouteOptions { MapId = 1, FieldInstanceName = "default", HttpBaseUrl = options.Value.FieldServerUrl, TcpHost = options.Value.FieldGameHost, TcpPort = options.Value.FieldGamePort }];
        if (configured.Any(route => route.MapId <= 0 || string.IsNullOrWhiteSpace(route.FieldInstanceName)
                || !Uri.TryCreate(route.HttpBaseUrl, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(route.TcpHost) || route.TcpPort is < 1 or > 65535)
            || configured.GroupBy(route => route.MapId).Any(group => group.Count() != 1))
            throw new InvalidOperationException("Gateway field routes are invalid.");
        _routes = configured.ToDictionary(route => route.MapId);
    }
    public bool TryGet(int mapId, out FieldRouteOptions route) => _routes.TryGetValue(mapId, out route!);
    public IReadOnlyCollection<FieldRouteOptions> Routes => _routes.Values.ToArray();
}
