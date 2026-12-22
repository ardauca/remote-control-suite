using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RemoteAgent.Configuration;
using RemoteAgent.Core;
using RemoteAgent.Network;
using RemoteAgent.Platform.Input;
using RemoteAgent.UI;

namespace RemoteAgent;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            return RunApp(args);
        }
        catch (Exception ex)
        {
            FileLoggerProvider.WriteCrashLog(ex);
            return 1;
        }
    }

    private static int RunApp(string[] args)
    {
        bool startInTray = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(a, "-tray", StringComparison.OrdinalIgnoreCase));

        var builder = WebApplication.CreateBuilder(args);

        // 1. Configuration
        builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.SectionName));
        var agentOptions = builder.Configuration.GetSection(AgentOptions.SectionName).Get<AgentOptions>() ?? new AgentOptions();

        // 2. Logging
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.Logging.AddDebug();
        builder.Logging.AddProvider(new FileLoggerProvider());

        // 3. Kestrel Configuration (dual-stack IPv4 + IPv6 for reliable iOS .local connections)
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(agentOptions.Port);
        });

        // 4. Register Services
        builder.Services.AddSingleton<IInputSimulator, WindowsInputSimulator>();
        builder.Services.AddSingleton<Platform.Audio.IAudioManager, Platform.Audio.WindowsAudioManager>();
        builder.Services.AddSingleton<Platform.Media.IMediaManager, Platform.Media.WindowsMediaManager>();
        builder.Services.AddSingleton<Platform.SystemControl.ISystemControlManager, Platform.SystemControl.WindowsSystemControlManager>();
        builder.Services.AddSingleton<Platform.Screen.IScreenCaptureEngine, Platform.Screen.DxgiScreenCaptureEngine>();
        builder.Services.AddSingleton<Platform.Screen.ScreenStreamCoordinator>();
        builder.Services.AddSingleton<Platform.Clipboard.WindowsClipboardManager>();
        builder.Services.AddSingleton<Platform.Files.FileTransferService>();
        builder.Services.AddSingleton<Platform.Deck.DeckConfigManager>();
        builder.Services.AddSingleton<Platform.Windows.WindowManager>();
        builder.Services.AddSingleton<Platform.Telemetry.SystemTelemetryService>();
        builder.Services.AddSingleton<Platform.Audio.AudioStreamService>();
        builder.Services.AddSingleton<Platform.WebRtc.WebRtcSessionManager>();
        builder.Services.AddSingleton<Security.PairingManager>();
        builder.Services.AddSingleton<AgentWebSocketManager>();
        builder.Services.AddSingleton<UpdateCheckerService>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateCheckerService>());
        builder.Services.Configure<FormOptions>(o =>
        {
            o.MultipartBodyLengthLimit = Platform.Files.FileTransferService.MaxUploadSizeBytes;
        });
        if (agentOptions.EnableDiscovery)
        {
            builder.Services.AddHostedService<Network.MdnsResponderService>();
        }
        builder.Services.AddCors(options =>
        {
            var mdnsHostname = SystemInfoHelper.GetMdnsHostname();
            options.AddDefaultPolicy(policy =>
            {
                policy.SetIsOriginAllowed(origin =>
                {
                    if (string.IsNullOrEmpty(origin)) return false;
                    if (Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                    {
                        var host = uri.Host.Trim('[', ']');
                        // Localhost, loopback, machine name, or single-label .local mDNS hostname
                        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                            host.Equals("127.0.0.1", StringComparison.Ordinal) ||
                            host.Equals("::1", StringComparison.Ordinal) ||
                            host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
                            host.Equals(mdnsHostname, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
                        {
                            var label = host[..^".local".Length];
                            if (!string.IsNullOrEmpty(label) && !label.Contains('.'))
                            {
                                return true;
                            }
                        }

                        // Tailscale MagicDNS (*.ts.net)
                        if (host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
                        {
                            var prefix = host[..^".ts.net".Length];
                            if (!string.IsNullOrEmpty(prefix) && !prefix.StartsWith('.') && !prefix.EndsWith('.'))
                            {
                                return true;
                            }
                        }

                        // Explicitly configured allowed origins/hosts
                        if (agentOptions.AllowedOrigins.Count > 0)
                        {
                            var normalizedOrigin = origin.TrimEnd('/');
                            foreach (var allowed in agentOptions.AllowedOrigins)
                            {
                                if (string.IsNullOrWhiteSpace(allowed)) continue;
                                var trimmed = allowed.Trim().TrimEnd('/');
                                if (normalizedOrigin.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                                    host.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                                {
                                    return true;
                                }
                            }
                        }

                        // Private LAN IPv4 (RFC 1918), Tailscale CGNAT (100.64.0.0/10), link-local, loopback, IPv6 loopback/link-local/ULA
                        if (IPAddress.TryParse(host, out var ip))
                        {
                            if (ip.IsIPv4MappedToIPv6)
                            {
                                ip = ip.MapToIPv4();
                            }

                            var bytes = ip.GetAddressBytes();
                            if (bytes.Length == 4)
                            {
                                if (bytes[0] == 127) return true; // Loopback
                                if (bytes[0] == 10) return true; // 10.0.0.0/8
                                if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127) return true; // Tailscale CGNAT 100.64.0.0/10
                                if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) return true; // 172.16.0.0/12
                                if (bytes[0] == 192 && bytes[1] == 168) return true; // 192.168.0.0/16
                                if (bytes[0] == 169 && bytes[1] == 254) return true; // Link-local
                            }
                            else if (bytes.Length == 16)
                            {
                                if (IPAddress.IsLoopback(ip)) return true; // ::1
                                if (ip.IsIPv6LinkLocal) return true; // fe80::/10
                                if ((bytes[0] & 0xFE) == 0xFC) return true; // ULA fc00::/7
                            }
                        }
                    }
                    return false;
                })
                .AllowAnyHeader()
                .WithMethods("GET", "POST", "OPTIONS");
            });
        });

        var app = builder.Build();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("RemoteAgent.Program");
        var appLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        var wsManager = app.Services.GetRequiredService<AgentWebSocketManager>();
        var updateChecker = app.Services.GetRequiredService<UpdateCheckerService>();
        var optionsSnapshot = app.Services.GetRequiredService<IOptions<AgentOptions>>();

        logger.LogInformation("=================================================");
        logger.LogInformation(" Remote Control Suite - Windows Agent v{Version}", UpdateCheckerService.CurrentVersion);
        logger.LogInformation(" Machine: {MachineName}, OS: {OS}", Environment.MachineName, SystemInfoHelper.GetOsDescription());
        logger.LogInformation(" Listening on port: {Port}", agentOptions.Port);
        logger.LogInformation("=================================================");

        // 5. Middleware Pipeline
        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
        };
        if (!forwardedHeadersOptions.KnownProxies.Contains(IPAddress.Loopback))
        {
            forwardedHeadersOptions.KnownProxies.Add(IPAddress.Loopback);
        }
        if (!forwardedHeadersOptions.KnownProxies.Contains(IPAddress.IPv6Loopback))
        {
            forwardedHeadersOptions.KnownProxies.Add(IPAddress.IPv6Loopback);
        }
        app.UseForwardedHeaders(forwardedHeadersOptions);

        app.UseCors();

        var webSocketOptions = new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(agentOptions.HeartbeatIntervalSeconds)
        };
        app.UseWebSockets(webSocketOptions);

        // Client static files support (serves client PWA if built)
        var candidatePaths = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "server", "RemoteAgent", "wwwroot")
        };
        var clientDistPath = candidatePaths.FirstOrDefault(Directory.Exists) ?? candidatePaths[0];

        if (Directory.Exists(clientDistPath))
        {
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = new PhysicalFileProvider(clientDistPath)
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(clientDistPath)
            });
        }

        // 6. Route Handlers
        // Health endpoints
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        app.MapGet("/api/health", () =>
        {
            var ips = SystemInfoHelper.GetLocalIpAddresses();
            var mdnsHost = SystemInfoHelper.GetMdnsHostname();
            var tsInfo = SystemInfoHelper.GetTailscaleInfo(agentOptions.Port);
            var updateStatus = updateChecker.Status;
            return Results.Ok(new
            {
                status = "ok",
                timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                serverName = agentOptions.ServerName,
                version = UpdateCheckerService.CurrentVersion,
                os = SystemInfoHelper.GetOsDescription(),
                activeConnections = wsManager.ActiveConnectionCount,
                localIps = ips,
                mdnsHost,
                permanentUrl = SystemInfoHelper.GetPermanentUrl(agentOptions.Port),
                port = agentOptions.Port,
                tailscaleIp = tsInfo.IpAddress,
                tailscaleDns = tsInfo.DnsName,
                remoteUrl = tsInfo.RemoteUrl,
                macAddress = SystemInfoHelper.GetPrimaryMacAddress(),
                language = agentOptions.Language,
                latestVersion = updateStatus.LatestVersion,
                updateAvailable = updateStatus.UpdateAvailable,
                updateUrl = updateStatus.ReleaseUrl
            });
        });

        // Helper to authenticate Bearer / ?token= requests and enforce capability checks
        static int AuthorizeHttpRequest(
            HttpContext context,
            Security.PairingManager pairingManager,
            AgentOptions options,
            string? requiredCapability)
        {
            string? token = null;
            var authHeader = context.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                token = authHeader.Substring(7).Trim();
            }
            else if (context.Request.Query.TryGetValue("token", out var qToken))
            {
                token = qToken.ToString();
            }

            if (string.IsNullOrEmpty(token))
            {
                return StatusCodes.Status401Unauthorized;
            }

            var remoteIp = context.Connection.RemoteIpAddress;
            if (remoteIp != null && remoteIp.IsIPv4MappedToIPv6)
            {
                remoteIp = remoteIp.MapToIPv4();
            }
            var clientIp = remoteIp?.ToString();

            if (pairingManager.ValidateToken(token, out var pairedDevice, clientIp))
            {
                if (requiredCapability != null &&
                    pairedDevice != null &&
                    !pairedDevice.Capabilities.Any(c => c.Equals(requiredCapability, StringComparison.OrdinalIgnoreCase)))
                {
                    return StatusCodes.Status403Forbidden;
                }
                return StatusCodes.Status200OK;
            }

            if (!string.IsNullOrEmpty(options.AuthToken) && token == options.AuthToken)
            {
                return StatusCodes.Status200OK;
            }

            return StatusCodes.Status401Unauthorized;
        }

        // File Transfer endpoints (Secured with pairing token + files.transfer capability)
        app.MapGet("/api/files/roots", (
            HttpContext context,
            Platform.Files.FileTransferService fileService,
            Security.PairingManager pairingManager,
            IOptions<AgentOptions> options) =>
        {
            int authStatus = AuthorizeHttpRequest(context, pairingManager, options.Value, Security.SecurityCapabilities.FilesTransfer);
            if (authStatus != StatusCodes.Status200OK)
            {
                return Results.StatusCode(authStatus);
            }

            return Results.Ok(fileService.GetRoots());
        });

        app.MapGet("/api/files/list", (
            HttpContext context,
            Platform.Files.FileTransferService fileService,
            Security.PairingManager pairingManager,
            IOptions<AgentOptions> options) =>
        {
            int authStatus = AuthorizeHttpRequest(context, pairingManager, options.Value, Security.SecurityCapabilities.FilesTransfer);
            if (authStatus != StatusCodes.Status200OK)
            {
                return Results.StatusCode(authStatus);
            }

            var root = context.Request.Query["root"].ToString();
            var subPath = context.Request.Query["subPath"].ToString();
            if (!fileService.TryListDirectory(root, subPath, out var listResponse, out var statusCode, out var error))
            {
                return Results.Json(new { error }, statusCode: statusCode);
            }

            return Results.Ok(listResponse);
        });

        app.MapPost("/api/files/upload", async (
            HttpContext context,
            Platform.Files.FileTransferService fileService,
            Security.PairingManager pairingManager,
            IOptions<AgentOptions> options,
            CancellationToken ct) =>
        {
            int authStatus = AuthorizeHttpRequest(context, pairingManager, options.Value, Security.SecurityCapabilities.FilesTransfer);
            if (authStatus != StatusCodes.Status200OK)
            {
                return Results.StatusCode(authStatus);
            }

            var maxBodyFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (maxBodyFeature != null && !maxBodyFeature.IsReadOnly)
            {
                maxBodyFeature.MaxRequestBodySize = Platform.Files.FileTransferService.MaxUploadSizeBytes;
            }

            if (!context.Request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart/form-data upload." });
            }

            IFormCollection form;
            try
            {
                form = await context.Request.ReadFormAsync(ct);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = $"Invalid upload form data: {ex.Message}" });
            }

            if (form.Files.Count == 0)
            {
                return Results.BadRequest(new { error = "No files provided." });
            }

            var uploaded = new List<Network.Protocol.UploadedFileInfo>();
            foreach (var file in form.Files)
            {
                if (file.Length > Platform.Files.FileTransferService.MaxUploadSizeBytes)
                {
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                }

                await using var stream = file.OpenReadStream();
                var saved = await fileService.SaveUploadAsync(file.FileName, stream, ct);
                uploaded.Add(saved);
            }

            return Results.Ok(new Network.Protocol.FileUploadResponse { Uploaded = uploaded });
        }).DisableAntiforgery();

        app.MapGet("/api/files/download", (
            HttpContext context,
            Platform.Files.FileTransferService fileService,
            Security.PairingManager pairingManager,
            IOptions<AgentOptions> options) =>
        {
            int authStatus = AuthorizeHttpRequest(context, pairingManager, options.Value, Security.SecurityCapabilities.FilesTransfer);
            if (authStatus != StatusCodes.Status200OK)
            {
                return Results.StatusCode(authStatus);
            }

            var root = context.Request.Query["root"].ToString();
            var subPath = context.Request.Query["subPath"].ToString();
            if (!fileService.TryResolveDownloadFile(root, subPath, out var fullPath, out var fileName, out var statusCode, out var error))
            {
                return Results.Json(new { error }, statusCode: statusCode);
            }

            return Results.File(fullPath, "application/octet-stream", fileDownloadName: fileName, enableRangeProcessing: true);
        });

        // Screen Snapshot endpoint (Secured with cryptographic pairing token or Bearer header)
        app.MapGet("/api/screen/snapshot", (
            HttpContext context, 
            Platform.Screen.ScreenStreamCoordinator coordinator, 
            Security.PairingManager pairingManager, 
            IOptions<AgentOptions> options) =>
        {
            string? token = null;
            var authHeader = context.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                token = authHeader.Substring(7).Trim();
            }
            else if (context.Request.Query.TryGetValue("token", out var qToken))
            {
                token = qToken.ToString();
            }

            bool authorized = false;
            if (!string.IsNullOrEmpty(token))
            {
                authorized = pairingManager.ValidateToken(token, out _) || 
                             (!string.IsNullOrEmpty(options.Value.AuthToken) && token == options.Value.AuthToken);
            }

            if (!authorized)
            {
                return Results.Unauthorized();
            }

            int monitor = 0;
            if (context.Request.Query.TryGetValue("monitor", out var mVal) && int.TryParse(mVal, out var m)) monitor = m;

            float scale = 1.0f;
            if (context.Request.Query.TryGetValue("scale", out var sVal) && float.TryParse(sVal, System.Globalization.CultureInfo.InvariantCulture, out var s)) scale = s;

            int quality = 85;
            if (context.Request.Query.TryGetValue("quality", out var qVal) && int.TryParse(qVal, out var q)) quality = q;

            var frame = coordinator.CaptureSnapshot(monitor, scale, quality);
            if (frame == null)
            {
                return Results.Problem("Failed to capture screen", statusCode: 500);
            }

            return Results.File(frame.Data, "image/jpeg");
        });

        // WebSocket endpoint
        app.Map("/ws", async context =>
        {
            if (context.WebSockets.IsWebSocketRequest)
            {
                using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
                await wsManager.HandleConnectionAsync(context, webSocket);
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connection expected at /ws");
            }
        });

        // Fallback root handler when client is not yet built to wwwroot
        app.MapFallback(async context =>
        {
            var indexPath = Path.Combine(clientDistPath, "index.html");
            if (File.Exists(indexPath))
            {
                context.Response.ContentType = "text/html";
                await context.Response.SendFileAsync(indexPath);
                return;
            }

            var ips = SystemInfoHelper.GetLocalIpAddresses();
            var permanentUrl = SystemInfoHelper.GetPermanentUrl(agentOptions.Port);
            var ipListHtml = string.Join("", ips.Select(ip => $"<li><code>http://{ip}:{agentOptions.Port}</code></li>"));

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="UTF-8">
                <meta name="viewport" content="width=device-width, initial-scale=1.0">
                <title>Remote Control Suite - Agent Running</title>
                <style>
                    body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; background: #0f172a; color: #f8fafc; padding: 2rem; max-width: 600px; margin: 0 auto; }
                    .card { background: #1e293b; border-radius: 12px; padding: 1.5rem; border: 1px solid #334155; }
                    h1 { font-size: 1.5rem; margin-top: 0; color: #38bdf8; }
                    .badge { background: #10b981; color: white; padding: 4px 8px; border-radius: 9999px; font-size: 0.75rem; font-weight: bold; }
                    code { background: #0f172a; padding: 2px 6px; border-radius: 4px; color: #f43f5e; }
                    ul { line-height: 1.8; }
                </style>
            </head>
            <body>
                <div class="card">
                    <h1>Remote Control Suite <span class="badge">AGENT RUNNING</span></h1>
                    <p>The Windows Agent is active and listening for iPhone client connections.</p>
                    <p><strong>Permanent URL:</strong> <code>{{permanentUrl}}</code></p>
                    <p><strong>Port:</strong> {{agentOptions.Port}}</p>
                    <p><strong>WebSocket Endpoint:</strong> <code>ws://&lt;HOST&gt;:{{agentOptions.Port}}/ws</code></p>
                    <p><strong>Health Check:</strong> <a href="/api/health" style="color: #38bdf8;">/api/health</a></p>
                    <p><strong>Fallback IP Addresses:</strong></p>
                    <ul>{{ipListHtml}}</ul>
                </div>
            </body>
            </html>
            """);
        });

        // 7. Initialize Windows Forms Application & Dashboard
        ApplicationConfiguration.Initialize();
        var pairingManager = app.Services.GetRequiredService<Security.PairingManager>();
        var mainForm = new MainDashboardForm(optionsSnapshot, wsManager, pairingManager, appLifetime, startInTray, updateChecker);

        // Start Kestrel web host synchronously before opening UI
        try
        {
            app.StartAsync().GetAwaiter().GetResult();
            logger.LogInformation("Permanent URL: {PermanentUrl}", SystemInfoHelper.GetPermanentUrl(agentOptions.Port));
            var localIps = SystemInfoHelper.GetLocalIpAddresses();
            foreach (var ip in localIps)
            {
                logger.LogInformation("Agent reachable at: http://{Ip}:{Port}", ip, agentOptions.Port);
            }
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Failed to start Kestrel Web Host on port {Port}.", agentOptions.Port);
            MessageBox.Show(
                $"Failed to bind server to port {agentOptions.Port}:\n\n{ex.Message}\n\nPlease check if another process is using port {agentOptions.Port}.",
                "Server Startup Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 1;
        }

        // Run UI Event Loop on Main Thread
        Application.Run(mainForm);

        // Graceful stop when Form is closed
        try
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Ignore during termination
        }

        logger.LogInformation("RemoteAgent exited cleanly.");
        return 0;
    }
}
