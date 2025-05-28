using System;
using System.Collections.Generic;
using System.Linq;

namespace FrontHouseClient.Services
{
    /// <summary>
    /// Represents an IP session rather than a single HTTP connection.
    /// Since HTTP connections are short-lived (often just one request),
    /// we track all activity from an IP address as a "session".
    /// A session remains active as long as requests keep coming from that IP.
    /// After 5 minutes of inactivity, the session is considered closed.
    /// </summary>
    public class ConnectionInfo
    {
        // Connection Identity
        public string ConnectionId { get; set; } = string.Empty;  // Actually the IP address
        public string ClientIp { get; set; } = string.Empty;
        public int ClientPort { get; set; }
        public string? UserAgent { get; set; }
        
        // Connection Lifecycle
        public DateTime ConnectedAt { get; set; }
        public DateTime? DisconnectedAt { get; set; }
        public DateTime LastActivityAt { get; set; }  // Track last request time
        public bool IsActive { get; set; }
        
        // Request Statistics
        public int TotalRequests { get; set; }
        public int BlockedRequests { get; set; }
        public int AllowedRequests { get; set; }
        public int FailedRequests { get; set; } // 4xx/5xx responses
        
        // Security Metrics
        public int BlacklistHits { get; set; }
        public int RateLimitHits { get; set; }
        public int ModSecurityBlocks { get; set; }
        public double CredibilityScore => CalculateCredibility();
        
        // Traffic Metrics
        public long BytesReceived { get; set; }
        public long BytesSent { get; set; }
        public Dictionary<int, int> StatusCodeCounts { get; set; } = new();
        public HashSet<string> RequestedPaths { get; set; } = new HashSet<string>();
        
        // Protocol Information
        public string? Protocol { get; set; }
        public string? TlsVersion { get; set; }
        public string? TlsCipherSuite { get; set; }
        
        // Geographic Information (if available)
        public string? Country { get; set; }
        public string? City { get; set; }
        public string? ASN { get; set; }
        
        private double CalculateCredibility()
        {
            if (TotalRequests == 0) return 100.0;
            return ((double)(TotalRequests - BlockedRequests) / TotalRequests) * 100;
        }
    }
} 