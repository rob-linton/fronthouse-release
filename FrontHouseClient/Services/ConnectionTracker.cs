using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FrontHouseClient.Services
{
    public class ConnectionTracker
    {
        private readonly ConcurrentDictionary<string, ConnectionInfo> _connections = new();
        private readonly ILogger<ConnectionTracker> _logger;

        public ConnectionTracker(ILogger<ConnectionTracker> logger)
        {
            _logger = logger;
        }

        public ConnectionInfo GetOrCreateConnection(string connectionId, HttpContext context)
        {
            return _connections.GetOrAdd(connectionId, id =>
            {
                var connection = context.Connection;
                var request = context.Request;

                var connectionInfo = new ConnectionInfo
                {
                    ConnectionId = id,
                    ClientIp = connection.RemoteIpAddress?.ToString() ?? "unknown",
                    ClientPort = connection.RemotePort,
                    UserAgent = request.Headers["User-Agent"].FirstOrDefault(),
                    ConnectedAt = DateTime.UtcNow,
                    IsActive = true,
                    Protocol = request.Protocol,
                    TlsVersion = GetTlsVersion(context),
                    TlsCipherSuite = GetCipherSuite(context)
                };

                _logger.LogInformation($"New connection tracked: {connectionInfo.ClientIp}:{connectionInfo.ClientPort}");
                return connectionInfo;
            });
        }

        public void MarkConnectionClosed(string connectionId)
        {
            if (_connections.TryGetValue(connectionId, out var connection))
            {
                connection.IsActive = false;
                connection.DisconnectedAt = DateTime.UtcNow;
                _logger.LogInformation($"Connection closed: {connection.ClientIp}:{connection.ClientPort}");
            }
        }

        public IEnumerable<ConnectionInfo> GetActiveConnections()
        {
            return _connections.Values.Where(c => c.IsActive).ToList();
        }

        public IEnumerable<ConnectionInfo> GetAllConnections()
        {
            return _connections.Values.ToList();
        }

        public IEnumerable<ConnectionInfo> GetAndRemoveClosedConnections()
        {
            var closedConnections = new List<ConnectionInfo>();
            var keysToRemove = new List<string>();

            foreach (var kvp in _connections)
            {
                if (!kvp.Value.IsActive && kvp.Value.DisconnectedAt.HasValue &&
                    DateTime.UtcNow - kvp.Value.DisconnectedAt.Value > TimeSpan.FromMinutes(5))
                {
                    closedConnections.Add(kvp.Value);
                    keysToRemove.Add(kvp.Key);
                }
            }

            foreach (var key in keysToRemove)
            {
                _connections.TryRemove(key, out _);
            }

            return closedConnections;
        }

        private string? GetTlsVersion(HttpContext context)
        {
            try
            {
                // For now, we'll use the protocol header if available
                // TLS information might be available through headers from reverse proxy
                if (context.Request.Headers.TryGetValue("X-SSL-Protocol", out var protocol))
                {
                    return protocol.ToString();
                }
                
                // Check if request is HTTPS
                if (context.Request.IsHttps)
                {
                    return "TLS"; // Generic TLS indicator
                }
                
                return null;
            }
            catch
            {
                return null;
            }
        }

        private string? GetCipherSuite(HttpContext context)
        {
            try
            {
                // Similar approach for cipher suite
                if (context.Request.Headers.TryGetValue("X-SSL-Cipher", out var cipher))
                {
                    return cipher.ToString();
                }
                
                return null;
            }
            catch
            {
                return null;
            }
        }
    }
} 