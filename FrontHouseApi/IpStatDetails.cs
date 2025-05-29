namespace FrontHouse
{
    public class IpStatDetails
    {
        public string ip { get; set; } = string.Empty;
        public int totalConnections { get; set; }
        public int activeConnections { get; set; }
        public long totalRequests { get; set; }
        public long blockedRequests { get; set; }
        public int failedRequests { get; set; }
        public double credibility { get; set; }
        public bool isBlocked { get; set; }
        public DateTime lastSeen { get; set; } = DateTime.MinValue;
        public string source { get; set; } = string.Empty;
    }
} 