using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Netor.Saynextor.Tools.Mcp;

/// <summary>
/// A single MCP server connection that can call one tool. Implemented by the stdio and
/// http transports so the router stays independent of how a server is reached.
/// </summary>
public interface IMcpToolSession
{
    Task<JsonDocument> CallToolAsync(string toolName, JsonObject arguments, CancellationToken cancellationToken = default);
}