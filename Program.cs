using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OneMinusBuds.Audio;
using OneMinusBuds.Desktop;
using OneMinusBuds.Protocol;
using OneMinusBuds.Services;
#if DEBUG
using OneMinusBuds.Tests;
#endif

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if DEBUG
        if (args.Contains("--test", StringComparer.OrdinalIgnoreCase))
        {
            Environment.Exit(ProtocolSelfTest.RunAll());
        }
#endif

        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            bool silentUninstall = args.Contains("--silent", StringComparer.OrdinalIgnoreCase) || args.Contains("-s", StringComparer.OrdinalIgnoreCase);
            Environment.Exit(DesktopTrayApp.RunUninstall(silentUninstall));
        }

        bool headless = args.Contains("--headless", StringComparer.OrdinalIgnoreCase) ||
                        args.Contains("--server", StringComparer.OrdinalIgnoreCase);
        bool trayOnly = args.Contains("--tray-only", StringComparer.OrdinalIgnoreCase);

        Mutex? instanceMutex = null;
        EventWaitHandle? activateEvent = null;

        if (!headless)
        {
            instanceMutex = new Mutex(true, DesktopTrayApp.SingleInstanceMutexName, out bool isFirstInstance);
            if (!isFirstInstance)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(DesktopTrayApp.ActivateEventName, out var existingEv))
                    {
                        using (existingEv) existingEv.Set();
                    }
                }
                catch { }
                instanceMutex.Dispose();
                return;
            }
            activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, DesktopTrayApp.ActivateEventName);
        }

        try
        {
            var hostArgs = args.Where(a =>
                !string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(a, "--server", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(a, "--tray-only", StringComparison.OrdinalIgnoreCase)).ToArray();

            int port = DesktopTrayApp.ResolvePort(5188);
            string baseUrl = $"http://127.0.0.1:{port}";

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = hostArgs,
                ContentRootPath = AppContext.BaseDirectory,
                WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
            });

            builder.WebHost.UseUrls(baseUrl);
            if (!headless)
            {
                builder.Logging.SetMinimumLevel(LogLevel.Warning);
            }

            builder.Services.ConfigureHttpJsonOptions(o =>
            {
                o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            });

            builder.Services.AddSingleton<BudsSessionService>();
            builder.Services.AddSingleton<UpdateService>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<BudsSessionService>());

            var app = builder.Build();
            using var shutdownCts = new CancellationTokenSource();
            ConfigureEndpoints(app, shutdownCts);

            var updater = app.Services.GetRequiredService<UpdateService>();

            if (headless)
            {
                _ = Task.Run(() => updater.CheckForUpdatesAsync(shutdownCts.Token));
                app.Run();
                return;
            }

            app.StartAsync(shutdownCts.Token).GetAwaiter().GetResult();
            var session = app.Services.GetRequiredService<BudsSessionService>();
            _ = Task.Run(async () =>
            {
                await Task.Delay(2500, shutdownCts.Token);
                await updater.CheckForUpdatesAsync(shutdownCts.Token);
            }, shutdownCts.Token);

            try
            {
                DesktopTrayApp.RunTrayLoop(baseUrl, session, updater, activateEvent!, shutdownCts, !trayOnly);
            }
            finally
            {
                shutdownCts.Cancel();
                try { app.StopAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(3)); } catch { }
                app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            activateEvent?.Dispose();
            if (instanceMutex != null)
            {
                try { instanceMutex.ReleaseMutex(); } catch { }
                instanceMutex.Dispose();
            }
        }
    }

    private static void ConfigureEndpoints(WebApplication app, CancellationTokenSource shutdownCts)
    {
        var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        // Live WebSocket hub for real-time telemetry, update alerts, and packet logs
        var sockets = new ConcurrentDictionary<Guid, WebSocket>();
        var session = app.Services.GetRequiredService<BudsSessionService>();
        var updater = app.Services.GetRequiredService<UpdateService>();

        async Task BroadcastJsonAsync(string type, object data)
        {
            if (sockets.IsEmpty) return;
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type, data }, jsonOptions));
            foreach (var kv in sockets)
            {
                if (kv.Value.State != WebSocketState.Open)
                {
                    sockets.TryRemove(kv.Key, out _);
                    continue;
                }
                try
                {
                    await kv.Value.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
                }
                catch
                {
                    sockets.TryRemove(kv.Key, out _);
                }
            }
        }

        session.StateChanged += snap => _ = BroadcastJsonAsync("state", snap);
        session.PacketLogged += pkt => _ = BroadcastJsonAsync("packet", pkt);
        updater.StatusChanged += up => _ = BroadcastJsonAsync("update", up);

        app.UseWebSockets();
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                ctx.Context.Response.Headers["Cache-Control"] = "no-cache, no-store, must-revalidate";
                ctx.Context.Response.Headers["Pragma"] = "no-cache";
                ctx.Context.Response.Headers["Expires"] = "0";
            }
        });

        app.Map("/ws", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var id = Guid.NewGuid();
            sockets[id] = ws;

            byte[] initBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "state", data = session.GetSnapshot() }, jsonOptions));
            await ws.SendAsync(initBytes, WebSocketMessageType.Text, true, ctx.RequestAborted);

            byte[] initUpdate = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "update", data = updater.GetStatus() }, jsonOptions));
            await ws.SendAsync(initUpdate, WebSocketMessageType.Text, true, ctx.RequestAborted);

            var recvBuf = new byte[1024];
            try
            {
                while (ws.State == WebSocketState.Open && !ctx.RequestAborted.IsCancellationRequested)
                {
                    var res = await ws.ReceiveAsync(recvBuf, ctx.RequestAborted);
                    if (res.MessageType == WebSocketMessageType.Close) break;
                }
            }
            catch { }
            finally
            {
                sockets.TryRemove(id, out _);
            }
        });

        app.MapGet("/api/state", () => Results.Json(session.GetSnapshot(), jsonOptions));
        app.MapGet("/api/devices", () => Results.Json(session.GetPairedDevices(), jsonOptions));
        app.MapGet("/api/update", () => Results.Json(updater.GetStatus(), jsonOptions));

        app.MapPost("/api/update/check", async () =>
        {
            var status = await updater.CheckForUpdatesAsync();
            return Results.Json(status, jsonOptions);
        });

        app.MapPost("/api/update/install", async () =>
        {
            var (ok, msg) = await updater.DownloadAndLaunchInstallerAsync(() =>
            {
                shutdownCts.Cancel();
                try { app.Lifetime.StopApplication(); } catch { }
                try { System.Windows.Forms.Application.Exit(); } catch { }
            });
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/connect", (ConnectReq? req) =>
        {
            session.RequestConnect(req?.Mac);
            return Results.Ok(new { ok = true, message = "Connecting..." });
        });

        app.MapPost("/api/disconnect", () =>
        {
            session.RequestDisconnect();
            return Results.Ok(new { ok = true, message = "Disconnected." });
        });

        app.MapPost("/api/refresh", async () =>
        {
            await session.RefreshAllAsync();
            return Results.Ok(new { ok = true, message = "State refresh requested." });
        });

        app.MapPost("/api/anc", async (AncReq req) =>
        {
            var (ok, msg) = await session.SetAncModeAsync(req.Mode);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/anc-hold", async (AncHoldReq req) =>
        {
            var (ok, msg) = await session.SetAncHoldCycleAsync(req.Modes ?? Array.Empty<string>());
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/eq/preset", async (EqPresetReq req) =>
        {
            var (ok, msg) = await session.SelectBuiltInEqAsync(req.Id);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/eq/custom", async (CustomEqReq req) =>
        {
            var (ok, msg) = await session.SaveCustomEqAsync(req.Action ?? "save", req.Id, req.Name ?? "Custom", req.Gains ?? Array.Empty<int>());
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/basswave", async (BassWaveReq req) =>
        {
            var (ok, msg) = await session.SetBassWaveAsync(req.Level);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/feature", async (FeatureReq req) =>
        {
            var (ok, msg) = await session.SetFeatureAsync(req.Id, req.On);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/gestures", async (GestureReq req) =>
        {
            var (ok, msg) = await session.UpdateGestureAsync(req.Dev, req.Act, req.Func);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/find", async (ToggleReq req) =>
        {
            var (ok, msg) = await session.FindBudsAsync(req.On);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/fit-test", async (ToggleReq req) =>
        {
            var (ok, msg) = await session.RunFitTestAsync(req.On);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        app.MapPost("/api/dual/connect", async (DualConnectReq req) =>
        {
            var (ok, msg) = await session.ConnectPairedDeviceAsync(req.Mac, req.Connect);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });

        // Per-App Windows Core Audio (WASAPI IChannelAudioVolume) Ear Splitter
        app.MapGet("/api/audio/sessions", () => Results.Json(PerAppAudioSplitter.GetActiveSessions(), jsonOptions));

        app.MapPost("/api/audio/split", (AudioSplitReq req) =>
        {
            var (ok, msg, snap) = PerAppAudioSplitter.SetAppChannelMode(req.Key, req.Pid, req.ProcessName, req.Mode);
            return ok ? Results.Ok(new { ok, message = msg, data = snap }) : Results.BadRequest(new { ok, message = msg, data = snap });
        });

        app.MapPost("/api/audio/reset", () =>
        {
            var (ok, msg, snap) = PerAppAudioSplitter.ResetAllToBoth();
            return Results.Ok(new { ok, message = msg, data = snap });
        });

        app.MapPost("/api/raw", async (RawReq req) =>
        {
            string cmdClean = (req.Cmd ?? "").Replace("0x", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (!ushort.TryParse(cmdClean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort cmd))
                return Results.BadRequest(new { ok = false, message = "Invalid hex command (expected e.g. 0106)." });

            byte[] payload;
            try
            {
                payload = ParseHexBytes(req.PayloadHex ?? "");
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, message = ex.Message });
            }

            var (ok, msg) = await session.SendCustomRawAsync(cmd, payload);
            return ok ? Results.Ok(new { ok, message = msg }) : Results.BadRequest(new { ok, message = msg });
        });
    }

    private static byte[] ParseHexBytes(string input)
    {
        var tokens = input.Split(new[] { ' ', '-', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1 && tokens[0].Length > 2 && tokens[0].Length % 2 == 0)
        {
            string s = tokens[0];
            var res = new byte[s.Length / 2];
            for (int i = 0; i < res.Length; i++)
                res[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return res;
        }
        return tokens.Select(t => Convert.ToByte(t.Replace("0x", "", StringComparison.OrdinalIgnoreCase), 16)).ToArray();
    }
}

public sealed record ConnectReq(string? Mac);
public sealed record AncReq(string Mode);
public sealed record AncHoldReq(string[]? Modes);
public sealed record EqPresetReq(int Id);
public sealed record CustomEqReq(string? Action, byte Id, string? Name, int[]? Gains);
public sealed record BassWaveReq(int Level);
public sealed record FeatureReq(byte Id, bool On);
public sealed record GestureReq(byte Dev, byte Act, byte Func);
public sealed record ToggleReq(bool On);
public sealed record DualConnectReq(string Mac, bool Connect);
public sealed record AudioSplitReq(string? Key, uint Pid, string? ProcessName, string Mode);
public sealed record RawReq(string Cmd, string? PayloadHex);
