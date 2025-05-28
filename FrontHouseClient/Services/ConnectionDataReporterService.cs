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
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("Connection data reporter service started");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Send active connections summary every 30 seconds
                    var activeConnections = _tracker.GetActiveConnections();
                    if (activeConnections.Any())
                    {
                        await SendConnectionBatch(activeConnections, "connections-active", stoppingToken);
                    }

                    // Send and remove closed connections
                    var closedConnections = _tracker.GetAndRemoveClosedConnections();
                    if (closedConnections.Any())
                    {
                        await SendConnectionBatch(closedConnections, "connections-closed", stoppingToken);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                }
                catch (TaskCanceledException)
                {
                    // Expected when cancellation is requested
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in connection data reporter");
                    await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                }
            }

            _logger.LogInformation("Connection data reporter service stopped");
        }

        private async Task SendConnectionBatch(IEnumerable<ConnectionInfo> connections, string tag, CancellationToken cancellationToken)
        {
            try
            {
                var client = _httpClientFactory.CreateClient();
                client.DefaultRequestHeaders.Add("X-API-KEY", _apiKey);
                client.DefaultRequestHeaders.Add("X-API-TOKEN", _token);

                var payload = new
                {
                    timestamp = DateTime.UtcNow,
                    serverInfo = new
                    {
                        hostname = Environment.MachineName,
                        version = VersionInfo.Version
                    },
                    connections = connections.Select(c => new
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

                var json = JsonConvert.SerializeObject(payload);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                var url = $"{_apiBaseUrl}/data/{tag}/{_apiKey}";
                
                _logger.LogInformation($"Sending {connections.Count()} {tag} to: {url}");

                var response = await client.PostAsync(url, content, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    _logger.LogDebug($"Successfully sent {connections.Count()} {tag} to API");
                }
                else
                {
                    _logger.LogWarning($"Failed to send connection data: {response.StatusCode} - {await response.Content.ReadAsStringAsync()}");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error sending {tag} connection batch");
            }
        }
    }
} 