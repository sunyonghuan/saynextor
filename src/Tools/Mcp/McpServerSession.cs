using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>A thin typed wrapper over an existing MCP JSON-RPC connection.</summary>
public sealed class McpServerSession : IMcpToolSession
{
    private const string ProtocolVersion = "2024-11-05";
    private readonly McpJsonRpc _rpc;

    public McpServerSession(McpJsonRpc rpc)
    {
        _rpc = rpc ?? throw new ArgumentNullException(nameof(rpc));
    }

    /// <summary>Sends the initialize request and then the notifications/initialized notification.</summary>
    public async Task<JsonDocument> InitializeAsync(string clientName, string clientVersion, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientName);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientVersion);

        var parameters = new JsonObject
        {
            ["protocolVersion"] = ProtocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject
            {
                ["name"] = clientName,
                ["version"] = clientVersion
            }
        };
        var response = await _rpc.SendAsync("initialize", parameters, token).ConfigureAwait(false);
        try
        {
            await _rpc.SendNotificationAsync("notifications/initialized", new JsonObject(), token).ConfigureAwait(false);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public Task<JsonDocument> ListToolsAsync(CancellationToken token = default) =>
        _rpc.SendAsync("tools/list", new JsonObject(), token);

    public Task<JsonDocument> CallToolAsync(string toolName, JsonObject args, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        ArgumentNullException.ThrowIfNull(args);

        return _rpc.SendAsync("tools/call", new JsonObject
        {
            ["name"] = toolName,
            ["arguments"] = args.DeepClone()
        }, token);
    }
}

