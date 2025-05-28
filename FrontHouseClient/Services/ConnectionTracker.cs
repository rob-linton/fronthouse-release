using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Threading;

namespace FrontHouseClient.Services
{
    /// <summary>
    /// Tracks client activity by IP address over time windows.
    /// Instead of tracking individual HTTP connections (which are short-lived),
    /// this tracks all activity from an IP address within a time window.
    /// A "session" is considered active if there has been a request within the last 5 minutes.
    /// </summary>
    public class ConnectionTracker : IDisposable
    {
        private readonly ConcurrentDictionary<string, ConnectionInfo> _connections = new();
        private readonly ILogger<ConnectionTracker> _logger;
        private readonly Timer _cleanupTimer;
        private const int SESSION_TIMEOUT_MINUTES = 5; // Consider a session closed after 5 minutes of inactivity
        private const int OLD_SESSION_CLEANUP_HOURS = 1; // Remove sessions older than 1 hour

        public ConnectionTracker(ILogger<ConnectionTracker> logger)
        {
            _logger = logger;
            Console.WriteLine("[ConnectionTracker] Service initialized - tracking IP sessions with 5-minute timeout");
            
            // Set up periodic cleanup every 10 minutes
            _cleanupTimer = new Timer(CleanupOldSessions, null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
        }

        public ConnectionInfo GetOrCreateConnection(string connectionId, HttpContext context)
        {
            var connection = context.Connection;
            var request = context.Request;

            // Check for forwarded IP first
            var clientIp = request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
                ?? request.Headers["X-Real-IP"].FirstOrDefault()
                ?? connection.RemoteIpAddress?.ToString() 
                ?? "unknown";

            // Use IP address as the key instead of connection ID for session tracking
            var sessionKey = clientIp;
            
            var connectionInfo = _connections.GetOrAdd(sessionKey, key =>
            {
                var newConnection = new ConnectionInfo
                {
                    ConnectionId = sessionKey,  // Use IP as the identifier
                    ClientIp = clientIp,
                    ClientPort = connection.RemotePort,
                    UserAgent = request.Headers["User-Agent"].FirstOrDefault(),
                    ConnectedAt = DateTime.UtcNow,
                    LastActivityAt = DateTime.UtcNow,
                    IsActive = true,
                    Protocol = request.Protocol,
                    TlsVersion = GetTlsVersion(context),
                    TlsCipherSuite = GetCipherSuite(context)
                };

                Console.WriteLine($"[ConnectionTracker] NEW SESSION: {clientIp} - First seen");
                Console.WriteLine($"[ConnectionTracker]   User-Agent: {newConnection.UserAgent ?? "None"}");
                Console.WriteLine($"[ConnectionTracker]   Protocol: {newConnection.Protocol}, TLS: {newConnection.TlsVersion ?? "None"}");
                Console.WriteLine($"[ConnectionTracker]   Active sessions: {_connections.Count(c => c.Value.IsActive) + 1}");
                
                _logger.LogInformation($"New session started: {clientIp}");
                return newConnection;
            });

            // Update last activity time for existing sessions
            connectionInfo.LastActivityAt = DateTime.UtcNow;
            
            // If session was marked inactive but is getting requests again, reactivate it
            if (!connectionInfo.IsActive)
            {
                Console.WriteLine($"[ConnectionTracker] REACTIVATED SESSION: {clientIp} - Was inactive, now active again");
                connectionInfo.IsActive = true;
                connectionInfo.DisconnectedAt = null;
            }
            
            return connectionInfo;
        }

        public void UpdateConnection(string connectionId, HttpContext context)
        {
            if (_connections.TryGetValue(connectionId, out var connectionInfo))
            {
                // Update last activity
                connectionInfo.LastActivityAt = DateTime.UtcNow;
                
                var path = context.Request.Path.ToString();
                var method = context.Request.Method;
                var statusCode = context.Response.StatusCode;
                
                // Use pattern matching to safely check and unbox values
                var wasBlocked = context.Items.TryGetValue("BlockedByBlacklist", out var blockedValue) && blockedValue is bool b1 && b1;
                var wasRateLimited = context.Items.TryGetValue("RateLimited", out var rateLimitedValue) && rateLimitedValue is bool b2 && b2;
                var wasWafBlocked = context.Items.TryGetValue("WafBlocked", out var wafBlockedValue) && wafBlockedValue is bool b3 && b3;

                // Update request counts
                connectionInfo.TotalRequests++;
                connectionInfo.RequestedPaths.Add(path);

                // Update bytes
                if (context.Items.TryGetValue("BytesReceived", out var bytesReceived))
                    connectionInfo.BytesReceived += Convert.ToInt64(bytesReceived);
                if (context.Items.TryGetValue("BytesSent", out var bytesSent))
                    connectionInfo.BytesSent += Convert.ToInt64(bytesSent);

                // Update status code counts
                if (!connectionInfo.StatusCodeCounts.ContainsKey(statusCode))
                    connectionInfo.StatusCodeCounts[statusCode] = 0;
                connectionInfo.StatusCodeCounts[statusCode]++;

                // Track blocking
                if (wasBlocked || wasRateLimited || wasWafBlocked)
                {
                    connectionInfo.BlockedRequests++;
                    Console.WriteLine($"[ConnectionTracker] BLOCKED REQUEST from {connectionInfo.ClientIp}: {method} {path}");
                    
                    if (wasBlocked)
                    {
                        connectionInfo.BlacklistHits++;
                        Console.WriteLine($"[ConnectionTracker]   Reason: Blacklist hit");
                    }
                    if (wasRateLimited)
                    {
                        connectionInfo.RateLimitHits++;
                        Console.WriteLine($"[ConnectionTracker]   Reason: Rate limit exceeded");
                    }
                    if (wasWafBlocked)
                    {
                        connectionInfo.ModSecurityBlocks++;
                        Console.WriteLine($"[ConnectionTracker]   Reason: WAF/ModSecurity block");
                    }
                }
                else if (statusCode >= 400)
                {
                    connectionInfo.FailedRequests++;
                    Console.WriteLine($"[ConnectionTracker] FAILED REQUEST from {connectionInfo.ClientIp}: {method} {path} - Status: {statusCode}");
                }
                else
                {
                    connectionInfo.AllowedRequests++;
                    if (connectionInfo.TotalRequests % 10 == 0) // Log every 10th allowed request
                    {
                        Console.WriteLine($"[ConnectionTracker] Allowed requests from {connectionInfo.ClientIp}: {connectionInfo.AllowedRequests} total");
                    }
                }

                // Log credibility updates
                if (connectionInfo.TotalRequests % 5 == 0) // Log credibility every 5 requests
                {
                    Console.WriteLine($"[ConnectionTracker] {connectionInfo.ClientIp} - Credibility: {connectionInfo.CredibilityScore:F1}% " +
                                    $"(Total: {connectionInfo.TotalRequests}, Blocked: {connectionInfo.BlockedRequests}, Failed: {connectionInfo.FailedRequests})");
                }
            }
            else
            {
                Console.WriteLine($"[ConnectionTracker] WARNING: Update requested for unknown connection: {connectionId}");
            }
        }

        public void MarkConnectionClosed(string connectionId)
        {
            if (_connections.TryGetValue(connectionId, out var connection))
            {
                connection.IsActive = false;
                connection.DisconnectedAt = DateTime.UtcNow;
                
                var duration = (connection.DisconnectedAt.Value - connection.ConnectedAt).TotalSeconds;
                Console.WriteLine($"[ConnectionTracker] CONNECTION CLOSED: {connection.ClientIp}:{connection.ClientPort} - ID: {connectionId}");
                Console.WriteLine($"[ConnectionTracker]   Duration: {duration:F1}s");
                Console.WriteLine($"[ConnectionTracker]   Total Requests: {connection.TotalRequests} " +
                                $"(Allowed: {connection.AllowedRequests}, Blocked: {connection.BlockedRequests}, Failed: {connection.FailedRequests})");
                Console.WriteLine($"[ConnectionTracker]   Final Credibility: {connection.CredibilityScore:F1}%");
                Console.WriteLine($"[ConnectionTracker]   Bytes: Received={connection.BytesReceived:N0}, Sent={connection.BytesSent:N0}");
                Console.WriteLine($"[ConnectionTracker]   Active connections remaining: {_connections.Count(c => c.Value.IsActive)}");
                
                _logger.LogInformation($"Connection closed: {connection.ClientIp}:{connection.ClientPort} after {duration:F1}s");
            }
            else
            {
                Console.WriteLine($"[ConnectionTracker] WARNING: Attempted to close unknown connection: {connectionId}");
            }
        }

        public IEnumerable<ConnectionInfo> GetActiveConnections()
        {
            var activeConnections = _connections.Values.Where(c => c.IsActive).ToList();
            Console.WriteLine($"[ConnectionTracker] Retrieving {activeConnections.Count} active connections for reporting");
            return activeConnections;
        }

        public IEnumerable<ConnectionInfo> GetAllConnections()
        {
            var allConnections = _connections.Values.ToList();
            Console.WriteLine($"[ConnectionTracker] Retrieving all {allConnections.Count} connections");
            return allConnections;
        }

        public IEnumerable<ConnectionInfo> GetAndRemoveClosedConnections()
        {
            var closedConnections = new List<ConnectionInfo>();
            var keysToRemove = new List<string>();
            
            // Count total closed connections for debugging
            var totalClosed = _connections.Values.Count(c => !c.IsActive);
            if (totalClosed > 0)
            {
                Console.WriteLine($"[ConnectionTracker] Checking {totalClosed} closed connections for removal eligibility");
            }

            foreach (var kvp in _connections)
            {
                if (!kvp.Value.IsActive && kvp.Value.DisconnectedAt.HasValue)
                {
                    var timeSinceClosed = DateTime.UtcNow - kvp.Value.DisconnectedAt.Value;
                    if (timeSinceClosed > TimeSpan.FromSeconds(10))  // Changed from 5 minutes to 10 seconds
                    {
                        closedConnections.Add(kvp.Value);
                        keysToRemove.Add(kvp.Key);
                    }
                    else if (totalClosed > 0) // Only log if there are closed connections
                    {
                        Console.WriteLine($"[ConnectionTracker]   Connection {kvp.Value.ClientIp} not yet eligible (closed {timeSinceClosed.TotalSeconds:F1}s ago, need 10s)");
                    }
                }
            }

            foreach (var key in keysToRemove)
            {
                if (_connections.TryRemove(key, out var removed))
                {
                    Console.WriteLine($"[ConnectionTracker] Removed old closed connection: {removed.ClientIp}:{removed.ClientPort}");
                }
            }

            if (closedConnections.Any())
            {
                Console.WriteLine($"[ConnectionTracker] Retrieved and removed {closedConnections.Count} closed connections for reporting");
                Console.WriteLine($"[ConnectionTracker]   Total connections in memory: {_connections.Count}");
            }

            return closedConnections;
        }

        public void CheckAndCloseInactiveSessions()
        {
            var now = DateTime.UtcNow;
            var inactiveThreshold = TimeSpan.FromMinutes(SESSION_TIMEOUT_MINUTES);
            var sessionsMarkedInactive = 0;

            foreach (var kvp in _connections)
            {
                if (kvp.Value.IsActive)
                {
                    var timeSinceLastActivity = now - kvp.Value.LastActivityAt;
                    if (timeSinceLastActivity > inactiveThreshold)
                    {
                        // Mark session as inactive
                        kvp.Value.IsActive = false;
                        kvp.Value.DisconnectedAt = now;
                        sessionsMarkedInactive++;
                        
                        var duration = (kvp.Value.DisconnectedAt.Value - kvp.Value.ConnectedAt).TotalMinutes;
                        Console.WriteLine($"[ConnectionTracker] SESSION TIMEOUT: {kvp.Value.ClientIp} - No activity for {timeSinceLastActivity.TotalMinutes:F1} minutes");
                        Console.WriteLine($"[ConnectionTracker]   Session duration: {duration:F1} minutes");
                        Console.WriteLine($"[ConnectionTracker]   Total requests: {kvp.Value.TotalRequests}");
                        Console.WriteLine($"[ConnectionTracker]   Final credibility: {kvp.Value.CredibilityScore:F1}%");
                    }
                }
            }
            
            if (sessionsMarkedInactive > 0)
            {
                Console.WriteLine($"[ConnectionTracker] Marked {sessionsMarkedInactive} sessions as inactive due to timeout");
                Console.WriteLine($"[ConnectionTracker]   Active sessions remaining: {_connections.Count(c => c.Value.IsActive)}");
            }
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

        private void CleanupOldSessions(object? state)
        {
            try
            {
                var now = DateTime.UtcNow;
                var oldThreshold = TimeSpan.FromHours(OLD_SESSION_CLEANUP_HOURS);
                var removedCount = 0;
                var markedInactiveCount = 0;
                var keysToRemove = new List<string>();

                Console.WriteLine($"[ConnectionTracker] Starting periodic cleanup of old sessions (threshold: {OLD_SESSION_CLEANUP_HOURS} hours)");

                foreach (var kvp in _connections)
                {
                    // For inactive sessions, check if they're old enough to remove completely
                    if (!kvp.Value.IsActive && kvp.Value.DisconnectedAt.HasValue)
                    {
                        var timeSinceClosed = now - kvp.Value.DisconnectedAt.Value;
                        if (timeSinceClosed > oldThreshold)
                        {
                            keysToRemove.Add(kvp.Key);
                        }
                    }
                    // For active sessions that haven't had activity in over an hour, mark as inactive
                    else if (kvp.Value.IsActive)
                    {
                        var timeSinceActivity = now - kvp.Value.LastActivityAt;
                        if (timeSinceActivity > oldThreshold)
                        {
                            kvp.Value.IsActive = false;
                            kvp.Value.DisconnectedAt = now;
                            markedInactiveCount++;
                            Console.WriteLine($"[ConnectionTracker] Marking stale session as inactive: {kvp.Value.ClientIp} (last activity: {timeSinceActivity.TotalMinutes:F1} minutes ago)");
                        }
                    }
                }

                // Remove old sessions
                foreach (var key in keysToRemove)
                {
                    if (_connections.TryRemove(key, out var removed))
                    {
                        removedCount++;
                        var sessionDuration = (removed.DisconnectedAt!.Value - removed.ConnectedAt).TotalMinutes;
                        Console.WriteLine($"[ConnectionTracker] Removed old session: {removed.ClientIp} (duration: {sessionDuration:F1} minutes, requests: {removed.TotalRequests})");
                    }
                }

                if (removedCount > 0 || markedInactiveCount > 0)
                {
                    Console.WriteLine($"[ConnectionTracker] Cleanup complete:");
                    Console.WriteLine($"[ConnectionTracker]   Marked inactive: {markedInactiveCount} sessions");
                    Console.WriteLine($"[ConnectionTracker]   Removed: {removedCount} old sessions");
                    Console.WriteLine($"[ConnectionTracker]   Total sessions in memory: {_connections.Count}");
                    Console.WriteLine($"[ConnectionTracker]   Active sessions: {_connections.Count(c => c.Value.IsActive)}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during old session cleanup");
                Console.WriteLine($"[ConnectionTracker] ERROR during cleanup: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _cleanupTimer.Dispose();
        }
    }
} 