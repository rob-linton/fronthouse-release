using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace FrontHouseClient.Services
{
    public class LogFileWatcherService : BackgroundService
    {
        private readonly string logsRoot = "/app/logs";
        private readonly string apiBaseUrl;
        private readonly string key;
        private readonly string token;
        private readonly ILogger<LogFileWatcherService> logger;

        public LogFileWatcherService(IServiceProvider services, ILogger<LogFileWatcherService> logger)
        {
            this.logger = logger;
            apiBaseUrl = EnvHelper.Require("API_BASE_URL");
            key = EnvHelper.Require("KEY");
            token = EnvHelper.Require("TOKEN");
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Directory.CreateDirectory(logsRoot);

            await ScanAndProcessExistingFilesAndFolders();

            using var watcher = new FileSystemWatcher(logsRoot)
            {
                IncludeSubdirectories = true,
                EnableRaisingEvents = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size
            };

            watcher.Created += async (s, e) =>
            {
                if (File.Exists(e.FullPath))
                {
                    await ProcessFileAsync(e.FullPath);
                }
            };

            _ = Task.Run(async () =>
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    await DeleteOldFolders();
                    await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
                }
            }, stoppingToken);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }

        private async Task ScanAndProcessExistingFilesAndFolders()
        {
            foreach (var file in Directory.EnumerateFiles(logsRoot, "*", SearchOption.AllDirectories))
            {
                await ProcessFileAsync(file);
            }
            await DeleteOldFolders();
        }

        private async Task ProcessFileAsync(string filePath)
        {
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    try
                    {
                        using (File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        break;
                    }
                    catch
                    {
                        await Task.Delay(500);
                    }
                }

                using var httpClient = new HttpClient();
                httpClient.DefaultRequestHeaders.Add("X-API-TOKEN", token);
                httpClient.DefaultRequestHeaders.Add("X-API-KEY", key);

                using var content = new MultipartFormDataContent();
                var fileContent = new StreamContent(File.OpenRead(filePath));
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                content.Add(fileContent, "file", Path.GetFileName(filePath));

                var url = $"{apiBaseUrl}/owasp/log/{key}";
                var response = await httpClient.PostAsync(url, content);

                if (response.IsSuccessStatusCode)
                {
                    File.Delete(filePath);
                    logger.LogInformation($"Uploaded and deleted log file: {filePath}");
                }
                else
                {
                    logger.LogWarning($"Failed to upload log file: {filePath}, Status: {response.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, $"Error processing log file: {filePath}");
            }
        }

        private async Task DeleteOldFolders()
        {
            var now = DateTime.UtcNow;
            foreach (var dir in Directory.EnumerateDirectories(logsRoot, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var dirInfo = new DirectoryInfo(dir);
                    var age = now - dirInfo.CreationTimeUtc;
                    if (age > TimeSpan.FromHours(24))
                    {
                        dirInfo.Delete(true);
                        logger.LogInformation($"Deleted old log folder: {dir}");
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, $"Error deleting folder: {dir}");
                }
            }
            await Task.CompletedTask;
        }
    }
} 