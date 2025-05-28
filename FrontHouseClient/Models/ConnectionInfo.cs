using System;
using System.Collections.Generic;

public class ConnectionInfo
{
    // Connection Identity
    public string ConnectionId { get; set; } = string.Empty;
    public string ClientIp { get; set; } = string.Empty;
    public int ClientPort { get; set; }
    public string? UserAgent { get; set; }
    
    // Connection Lifecycle
    public DateTime ConnectedAt { get; set; }
    public DateTime? DisconnectedAt { get; set; }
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
    public List<string> RequestedPaths { get; set; } = new();
    public Dictionary<int, int> StatusCodeCounts { get; set; } = new();
    
    // Protocol Information
    public string Protocol { get; set; } = string.Empty;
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