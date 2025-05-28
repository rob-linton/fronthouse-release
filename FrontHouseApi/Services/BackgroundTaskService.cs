using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FrontHouse.Services
{
    public class BackgroundTaskService : BackgroundService
    {
        private readonly Channel<Func<CancellationToken, Task>> _taskChannel;
        private readonly ILogger<BackgroundTaskService> _logger;

        public BackgroundTaskService(ILogger<BackgroundTaskService> logger)
        {
            _logger = logger;
            // Create unbounded channel for simplicity, but could be bounded for backpressure
            _taskChannel = Channel.CreateUnbounded<Func<CancellationToken, Task>>();
        }

        public async Task QueueBackgroundWorkItemAsync(Func<CancellationToken, Task> workItem)
        {
            if (workItem == null)
            {
                throw new ArgumentNullException(nameof(workItem));
            }

            await _taskChannel.Writer.WriteAsync(workItem);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var workItem in _taskChannel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await workItem(stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error occurred executing background task");
                }
            }
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            _taskChannel.Writer.TryComplete();
            await base.StopAsync(cancellationToken);
        }
    }

    // Extension for easy registration
    public static class BackgroundTaskServiceExtensions
    {
        public static IServiceCollection AddBackgroundTaskService(this IServiceCollection services)
        {
            services.AddSingleton<BackgroundTaskService>();
            services.AddHostedService(provider => provider.GetRequiredService<BackgroundTaskService>());
            return services;
        }
    }
} 