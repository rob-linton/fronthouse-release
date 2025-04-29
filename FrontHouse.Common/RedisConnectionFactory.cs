using StackExchange.Redis;

namespace FrontHouse.Common;

public static class RedisConnectionFactory
{
    private static readonly Dictionary<string, Lazy<IConnectionMultiplexer>> _connections = new();
    private static readonly object _lock = new();

    public static IConnectionMultiplexer GetConnection(string connectionString)
    {
        //Console.WriteLine($"🔌 Connecting to Redis: {connectionString}");
        
        lock (_lock)
        {
            if (!_connections.TryGetValue(connectionString, out var lazyConnection))
            {
                lazyConnection = new Lazy<IConnectionMultiplexer>(() => 
                {
                    var options = ParseConnectionString(connectionString);
                    Console.WriteLine($"📝 Redis configuration:");
                    Console.WriteLine($"   - ConnectionString: {connectionString}");
                    Console.WriteLine($"   - Endpoints: {string.Join(", ", options.EndPoints.Select(e => e.ToString()))}");
                    Console.WriteLine($"   - SSL: {options.Ssl}");
                    Console.WriteLine($"   - AbortOnConnectFail: {options.AbortOnConnectFail}");
                    Console.WriteLine($"   - User: {(string.IsNullOrEmpty(options.User) ? "none" : options.User)}");
                    Console.WriteLine($"   - Password: {(string.IsNullOrEmpty(options.Password) ? "none" : "****")}");
                    return ConnectionMultiplexer.Connect(options);
                });
                _connections[connectionString] = lazyConnection;
            }
            return lazyConnection.Value;
        }
    }

    public static IConnectionMultiplexer GetFromEnvironment(string envVarName = "REDIS_CONNECTION_STRING", string defaultValue = "redis://localhost:6379")
    {
        var connectionString = Environment.GetEnvironmentVariable(envVarName) ?? defaultValue;
        Console.WriteLine($"🔑 Using Redis connection string from environment variable '{envVarName}'");
        return GetConnection(connectionString);
    }

    private static ConfigurationOptions ParseConnectionString(string connectionString)
    {
        var options = new ConfigurationOptions
        {
            AbortOnConnectFail = false  // Enable continuous retry
        };

        try
        {
            if (connectionString.StartsWith("redis://") || connectionString.StartsWith("rediss://"))
            {
                var uri = new Uri(connectionString);
                
                // Set SSL based on scheme
                options.Ssl = uri.Scheme == "rediss";

                // Parse host and port
                options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);

                // Parse username and password from UserInfo
                if (!string.IsNullOrEmpty(uri.UserInfo))
                {
                    var credentials = uri.UserInfo.Split(':');
                    if (credentials.Length == 2)
                    {
                        // If we have both username and password
                        if (!string.IsNullOrEmpty(credentials[0]))
                        {
                            options.User = Uri.UnescapeDataString(credentials[0]);
                        }
                        options.Password = Uri.UnescapeDataString(credentials[1]);
                    }
                    else if (credentials.Length == 1)
                    {
                        // If we only have password (format redis://:<password>@host)
                        options.Password = Uri.UnescapeDataString(credentials[0]);
                    }
                }
            }
            else
            {
                // Handle legacy format (direct endpoint)
                options.EndPoints.Add(connectionString);
                options.Ssl = false;
            }

            return options;
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid Redis connection string format: {ex.Message}", nameof(connectionString));
        }
    }
} 