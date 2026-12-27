using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets.ConnectServer;

namespace Client.Main.Networking.Services
{
    /// <summary>
    /// Handles communication with the Connect Server:
    /// requesting server lists and game server connection info.
    /// </summary>
    public class ConnectServerService
    {
        // ───────────────────────── Fields ─────────────────────────

        private readonly ConnectionManager _connectionManager;
        private readonly ILogger<ConnectServerService> _logger;

        // ─────────────────────── Constructors ───────────────────────

        public ConnectServerService(
            ConnectionManager connectionManager,
            ILogger<ConnectServerService> logger)
        {
            _connectionManager = connectionManager;
            _logger = logger;
        }

        // ─────────────────────── Public Methods ───────────────────────

        /// <summary>
        /// Requests the list of available game servers from the Connect Server.
        /// </summary>
        public Task<bool> RequestServerListAsync() => SendRequestAsync(null);

        /// <summary>
        /// Requests connection information (IP and port) for the specified game server.
        /// </summary>
        /// <param name="serverId">The ID of the target game server.</param>
        public Task<bool> RequestConnectionInfoAsync(ushort serverId) => SendRequestAsync(serverId);

        private async Task<bool> SendRequestAsync(ushort? serverId)
        {
            bool written = false;
            try
            {
                var connection = _connectionManager.Connection;
                using var outputLock = await connection.OutputLock.LockAsync().ConfigureAwait(false);
                if (!connection.Connected)
                    return false;

                // OpenMU's generated send methods discard FlushResult, including a closed pipe.
                var output = connection.Output;
                int length = serverId.HasValue ? ConnectionInfoRequest.Length : ServerListRequest.Length;
                var memory = output.GetMemory(length).Slice(0, length);
                if (serverId.HasValue)
                    _ = new ConnectionInfoRequest(memory) { ServerId = serverId.Value };
                else
                    _ = new ServerListRequest(memory);
                output.Advance(length);
                written = true;
                var result = await output.FlushAsync().ConfigureAwait(false);
                if (result.IsCanceled || result.IsCompleted || !connection.Connected)
                    throw new InvalidOperationException("Connect Server request was not flushed.");
                return true;
            }
            catch (Exception ex) when (!written)
            {
                _logger.LogError(ex, "Error sending Connect Server request for server {ServerId}.", serverId);
                return false;
            }
        }
    }
}
