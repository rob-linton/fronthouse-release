using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using System.IO.Compression;

namespace FrontHouseClient.Services
{
    public class ConnectionDataReporterService : BackgroundService
    {
        private readonly ConnectionTracker _tracker;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ConnectionDataReporterService> _logger;
        private readonly string _apiKey;
        private readonly string _apiBaseUrl;
        private readonly string _token;
        private int _consecutiveFailures = 0;

        public ConnectionDataReporterService(
            ConnectionTracker tracker,
            IHttpClientFactory httpClientFactory,
            ILogger<ConnectionDataReporterService> logger)
        {
            _tracker = tracker;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _apiKey = EnvHelper.Require("KEY");
            _apiBaseUrl = EnvHelper.Require("API_BASE_URL");
            _token = EnvHelper.Require("TOKEN");
            
            Console.WriteLine("[ConnectionDataReporter] Service initialized");
            Console.WriteLine($"[ConnectionDataReporter]   API URL: {_apiBaseUrl}");
            Console.WriteLine($"[ConnectionDataReporter]   API Key: {_apiKey.Substring(0, Math.Min(8, _apiKey.Length))}...");
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Connection data reporter service started");
            Console.WriteLine("[ConnectionDataReporter] Service started - reporting every 30 seconds");
            Console.WriteLine("[ConnectionDataReporter] Note: HTTP connections are short-lived, so we track IP sessions instead");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    Console.WriteLine("[ConnectionDataReporter] Starting reporting cycle...");
                    
                    // First, check for and mark inactive sessions
                    _tracker.CheckAndCloseInactiveSessions();
                    
                    // For HTTP, we should report all sessions that have had recent activity
                    // and clean up old sessions periodically
                    
                    // Get ALL connections (both active and recently closed)
                    var allConnections = _tracker.GetAllConnections();
                    
                    // Since we now properly track active/inactive with timeout, just use IsActive
                    var activeConnections = allConnections.Where(c => c.IsActive).ToList();
                    var inactiveConnections = allConnections.Where(c => !c.IsActive).ToList();
                    
                    // Send active connections
                    if (activeConnections.Any())
                    {
                        Console.WriteLine($"[ConnectionDataReporter] Found {activeConnections.Count} active IP sessions to report");
                        await SendConnectionBatch(activeConnections, "connections-active", stoppingToken);
                    }
                    else
                    {
                        Console.WriteLine("[ConnectionDataReporter] No active sessions to report");
                    }

                    // Send and remove closed connections that are old enough
                    var closedConnections = _tracker.GetAndRemoveClosedConnections();
                    if (closedConnections.Any())
                    {
                        Console.WriteLine($"[ConnectionDataReporter] Found {closedConnections.Count()} closed sessions to report and remove");
                        await SendConnectionBatch(closedConnections, "connections-closed", stoppingToken);
                    }

                    // Reset consecutive failures on successful cycle
                    _consecutiveFailures = 0;
                    
                    Console.WriteLine("[ConnectionDataReporter] Reporting cycle complete. Waiting 30 seconds...");
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                }
                catch (TaskCanceledException)
                {
                    // Expected when cancellation is requested
                    Console.WriteLine("[ConnectionDataReporter] Service stopping due to cancellation");
                    break;
                }
                catch (Exception ex)
                {
                    _consecutiveFailures++;
                    var backoffSeconds = Math.Min(Math.Pow(2, _consecutiveFailures) * 10, 300); // Exponential backoff, max 5 minutes
                    
                    Console.WriteLine($"[ConnectionDataReporter] ERROR in reporting cycle: {ex.Message}");
                    Console.WriteLine($"[ConnectionDataReporter] Consecutive failures: {_consecutiveFailures}");
                    _logger.LogError(ex, "Error in connection data reporter");
                    
                    Console.WriteLine($"[ConnectionDataReporter] Waiting {backoffSeconds} seconds before retry...");
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }
            }

            _logger.LogInformation("Connection data reporter service stopped");
            Console.WriteLine("[ConnectionDataReporter] Service stopped");
        }

        private async Task SendConnectionBatch(IEnumerable<ConnectionInfo> connections, string tag, CancellationToken cancellationToken)
        {
            var correlationId = Guid.NewGuid().ToString();
            var retryCount = 0;
            const int maxRetries = 3;
            
            while (retryCount < maxRetries)
            {
                try
                {
                    var connectionList = connections.ToList();
                    Console.WriteLine($"[ConnectionDataReporter] Preparing to send {connectionList.Count} {tag} connections (CorrelationId: {correlationId})");
                    
                    var client = _httpClientFactory.CreateClient();
                    client.DefaultRequestHeaders.Add("X-API-Key", _apiKey);
                    client.DefaultRequestHeaders.Add("X-API-Token", _token);
                    client.DefaultRequestHeaders.Add("X-Correlation-Id", correlationId);

                    var payload = new
                    {
                        timestamp = DateTime.UtcNow,
                        correlationId = correlationId,
                        serverInfo = new
                        {
                            hostname = Environment.MachineName,
                            version = VersionInfo.Version
                        },
                        connections = connectionList.Select(c => new
                        {
                            id = c.ConnectionId,
                            ip = c.ClientIp,
                            port = c.ClientPort,
                            userAgent = c.UserAgent,
                            credibility = Math.Round(c.CredibilityScore, 2),
                            totalRequests = c.TotalRequests,
                            blockedRequests = c.BlockedRequests,
                            allowedRequests = c.AllowedRequests,
                            failedRequests = c.FailedRequests,
                            blacklistHits = c.BlacklistHits,
                            rateLimitHits = c.RateLimitHits,
                            modSecurityBlocks = c.ModSecurityBlocks,
                            active = c.IsActive,
                            connectedAt = c.ConnectedAt,
                            disconnectedAt = c.DisconnectedAt,
                            duration = (c.DisconnectedAt ?? DateTime.UtcNow) - c.ConnectedAt,
                            bytesReceived = c.BytesReceived,
                            bytesSent = c.BytesSent,
                            protocol = c.Protocol,
                            tlsVersion = c.TlsVersion,
                            tlsCipherSuite = c.TlsCipherSuite,
                            requestedPaths = c.RequestedPaths.Take(20), // Limit to top 20 paths
                            statusCodeCounts = c.StatusCodeCounts,
                            country = c.Country,
                            city = c.City,
                            asn = c.ASN
                        }).ToList()
                    };

                    // Log sample connection data
                    var sampleConnection = connectionList.FirstOrDefault();
                    if (sampleConnection != null)
                    {
                        Console.WriteLine($"[ConnectionDataReporter] Sample connection: {sampleConnection.ClientIp} - " +
                                        $"Requests: {sampleConnection.TotalRequests}, Credibility: {sampleConnection.CredibilityScore:F1}%");
                    }

                    var json = JsonConvert.SerializeObject(payload);
                    
                    // Compress payload if large
                    HttpContent content;
                    if (json.Length > 10240) // Compress if larger than 10KB
                    {
                        var compressedBytes = CompressString(json);
                        content = new ByteArrayContent(compressedBytes);
                        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                        content.Headers.ContentEncoding.Add("gzip");
                        Console.WriteLine($"[ConnectionDataReporter] Compressed payload: {json.Length} bytes -> {compressedBytes.Length} bytes");
                    }
                    else
                    {
                        content = new StringContent(json, Encoding.UTF8, "application/json");
                    }

                    var url = $"{_apiBaseUrl}/data/{tag}/{_apiKey}";
                    
                    Console.WriteLine($"[ConnectionDataReporter] Sending POST request to: {url}");
                    Console.WriteLine($"[ConnectionDataReporter] Payload size: {json.Length} bytes");

                    var response = await client.PostAsync(url, content, cancellationToken);

                    if (response.IsSuccessStatusCode)
                    {
                        Console.WriteLine($"[ConnectionDataReporter] ✓ Successfully sent {connectionList.Count} {tag} to API (Status: {response.StatusCode})");
                        _logger.LogDebug($"Successfully sent {connectionList.Count} {tag} to API");
                        return; // Success, exit retry loop
                    }
                    else
                    {
                        var responseBody = await response.Content.ReadAsStringAsync();
                        Console.WriteLine($"[ConnectionDataReporter] ✗ Failed to send data - Status: {response.StatusCode}");
                        Console.WriteLine($"[ConnectionDataReporter]   Response: {responseBody}");
                        _logger.LogWarning($"Failed to send connection data: {response.StatusCode} - {responseBody}");
                        
                        // Log specific error for authentication issues
                        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden || 
                            response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                        {
                            Console.WriteLine($"[ConnectionDataReporter] ⚠️  AUTHENTICATION ERROR: Check your API_KEY and TOKEN environment variables");
                            Console.WriteLine($"[ConnectionDataReporter]    Current API_KEY: {_apiKey.Substring(0, Math.Min(8, _apiKey.Length))}...");
                            return; // Don't retry auth errors
                        }
                        
                        // For server errors, retry
                        if ((int)response.StatusCode >= 500)
                        {
                            retryCount++;
                            if (retryCount < maxRetries)
                            {
                                var retryDelay = Math.Pow(2, retryCount) * 1000; // Exponential backoff
                                Console.WriteLine($"[ConnectionDataReporter] Retrying in {retryDelay}ms (attempt {retryCount + 1}/{maxRetries})");
                                await Task.Delay(TimeSpan.FromMilliseconds(retryDelay), cancellationToken);
                                continue;
                            }
                        }
                        
                        return; // Don't retry client errors
                    }
                }
                catch (Exception ex)
                {
                    retryCount++;
                    Console.WriteLine($"[ConnectionDataReporter] ✗ ERROR sending {tag} batch: {ex.Message} (attempt {retryCount}/{maxRetries})");
                    _logger.LogError(ex, $"Error sending {tag} connection batch");
                    
                    if (retryCount < maxRetries)
                    {
                        var retryDelay = Math.Pow(2, retryCount) * 1000; // Exponential backoff
                        Console.WriteLine($"[ConnectionDataReporter] Retrying in {retryDelay}ms");
                        await Task.Delay(TimeSpan.FromMilliseconds(retryDelay), cancellationToken);
                        continue;
                    }
                    
                    throw; // Re-throw after max retries
                }
            }
        }
        
        private static byte[] CompressString(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
            {
                gzip.Write(bytes, 0, bytes.Length);
            }
            return output.ToArray();
        }
    }
} 