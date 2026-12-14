using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FsxCoPilotBridge
{
    internal class Program
    {
        private static readonly SemaphoreSlim SendLock = new SemaphoreSlim(1, 1);
        private static readonly FlightInterpolator Interpolator = new FlightInterpolator();

        private static volatile string _role = "PM";
        private static volatile int _txIntervalMs = 33;
        private static long _lastTxMs;
        private static ClientWebSocket _ws;
        private static OverlayForm _overlay;

        private static async Task Main(string[] args)
        {
            string serverUrl = GetArg(args, "--server") ?? Prompt("URL do Servidor WebSocket", "ws://localhost:3100/ws");
            string room = GetArg(args, "--room") ?? Prompt("Codigo da Sala", "FSX01");
            string callsign = GetArg(args, "--name") ?? Prompt("Seu Callsign", "Piloto1");
            bool enableOverlay = !HasFlag(args, "--no-overlay");

            if (int.TryParse(GetArg(args, "--hz"), out int hz) && hz >= 10 && hz <= 60)
            {
                _txIntervalMs = Math.Max(16, 1000 / hz);
            }

            Console.WriteLine("\n=== FSX CoPilot Bridge v4.0 (Fase 4) ===");
            Console.WriteLine($"Servidor : {serverUrl}");
            Console.WriteLine($"Sala     : {room} | Callsign: {callsign}");
            Console.WriteLine($"HUD FSX  : {(enableOverlay ? "ATIVADO (F9 expande/recolhe)" : "Desativado (--no-overlay)")}");
            Console.WriteLine("Aguardando FSX: Steam Edition carregar na cabine...\n");

            using (var sim = new SimConnectClient())
            using (var cts = new CancellationTokenSource())
            {
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

                if (enableOverlay)
                {
                    StartOverlayThread(room, callsign, cts.Token);
                }

                sim.OnConnected += () =>
                {
                    _overlay?.UpdateRoomState(_role, sim.CurrentAircraftTitle, null);
                    _ = SendJsonAsync(new NetMessage
                    {
                        Type = "SIM_STATUS",
                        SimConnected = true,
                        Aircraft = sim.CurrentAircraftTitle
                    }, cts.Token);
                };

                sim.OnDisconnected += () =>
                {
                    _overlay?.UpdateRoomState(_role, "FSX Desconectado", null);
                    _ = SendJsonAsync(new NetMessage { Type = "SIM_STATUS", SimConnected = false }, cts.Token);
                };

                sim.OnTelemetrySample += (telemetry, snap) =>
                {
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    long interval = _role == "PF" ? _txIntervalMs : 1000;
                    if (!snap && now - _lastTxMs < interval) return;
                    _lastTxMs = now;

                    _ = SendJsonAsync(new NetMessage { Type = "TELEMETRY", State = telemetry, Snap = snap }, cts.Token);
                };

                sim.OnLocalCockpitChanges += (changes, isFullSync) =>
                {
                    _ = SendJsonAsync(new NetMessage
                    {
                        Type = "SYS_PATCH",
                        Changes = changes,
                        IsFullSync = isFullSync
                    }, cts.Token);
                };

                // Loop 60 Hz quando PM
                _ = Task.Run(async () =>
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        if (sim.IsConnected && _role == "PM" && Interpolator.TrySample(out var sampled))
                        {
                            sim.ApplyRemoteFlightState(sampled);
                        }
                        await Task.Delay(16, cts.Token);
                    }
                }, cts.Token);

                // Reconexao automatica com FSX
                _ = Task.Run(async () =>
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        if (!sim.IsConnected && sim.TryConnect())
                        {
                            sim.SetFrozen(_role == "PM", Interpolator.GetLatestRaw());
                        }
                        await Task.Delay(2000, cts.Token);
                    }
                }, cts.Token);

                // Loop WebSocket
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        _ws = new ClientWebSocket();
                        await _ws.ConnectAsync(new Uri(serverUrl), cts.Token);
                        Console.WriteLine($"[Rede] Conectado ao servidor {serverUrl}");

                        await SendJsonAsync(new NetMessage
                        {
                            Type = "JOIN",
                            Room = room,
                            Callsign = callsign,
                            ClientKind = "bridge"
                        }, cts.Token);

                        if (sim.IsConnected)
                        {
                            await SendJsonAsync(new NetMessage
                            {
                                Type = "SIM_STATUS",
                                SimConnected = true,
                                Aircraft = sim.CurrentAircraftTitle
                            }, cts.Token);
                        }

                        await ReceiveLoopAsync(_ws, sim, cts.Token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex) { Console.WriteLine($"[Rede] Desconectado ({ex.Message}). Tentando em 3s..."); }
                    finally { try { _ws?.Dispose(); } catch { } _ws = null; }

                    try { await Task.Delay(3000, cts.Token); } catch { break; }
                }

                try { _overlay?.Invoke((Action)(() => _overlay.Close())); } catch { }
            }
        }

        private static void StartOverlayThread(string room, string callsign, CancellationToken ct)
        {
            var uiThread = new Thread(() =>
            {
                try
                {
                    Application.EnableVisualStyles();
                    _overlay = new OverlayForm(room, callsign);
                    _overlay.OnHandoverClicked += () => _ = SendJsonAsync(new NetMessage { Type = "HANDOVER" }, ct);
                    _overlay.OnResyncClicked += () => _ = SendJsonAsync(new NetMessage { Type = "FORCE_RESYNC" }, ct);
                    _overlay.OnChecklistItemClicked += (itemId) => _ = SendJsonAsync(new NetMessage { Type = "CHECKLIST_TOGGLE", ItemId = itemId }, ct);
                    _overlay.OnModActionClicked += (cmd, val) => _ = SendJsonAsync(new NetMessage { Type = "MOD_ACTION", Command = cmd, Value = val }, ct);
                    Application.Run(_overlay);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[HUD] Overlay desativado ({ex.Message})");
                }
            })
            { IsBackground = true };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
        }

        private static async Task ReceiveLoopAsync(ClientWebSocket ws, SimConnectClient sim, CancellationToken ct)
        {
            var buf = new byte[32768];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using (var ms = new MemoryStream())
                {
                    WebSocketReceiveResult res;
                    do
                    {
                        res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                        if (res.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buf, 0, res.Count);
                    } while (!res.EndOfMessage);

                    string text = Encoding.UTF8.GetString(ms.ToArray());
                    NetMessage msg;
                    try { msg = JsonCodec.Deserialize(text); } catch { continue; }

                    if (msg.Type == "ROOM_STATE" && !string.IsNullOrEmpty(msg.Role))
                    {
                        if (_role != msg.Role)
                        {
                            var snap = Interpolator.GetLatestRaw();
                            _role = msg.Role;
                            Interpolator.Reset();
                            if (sim.IsConnected) sim.SetFrozen(_role == "PM", snap);
                        }
                        _overlay?.UpdateRoomState(_role, sim.CurrentAircraftTitle, msg.ActiveChaosKeys);
                        if (!string.IsNullOrEmpty(msg.Message)) Console.WriteLine($"[Sala] {msg.Message}");
                    }
                    else if (msg.Type == "TELEMETRY" && msg.State != null && _role == "PM")
                    {
                        Interpolator.Push(msg.State, msg.Snap);
                    }
                    else if (msg.Type == "SYS_PATCH" && msg.Changes != null && sim.IsConnected)
                    {
                        sim.ApplyRemoteCockpitPatch(msg.Changes);
                    }
                    else if (msg.Type == "REQUEST_FULL_SYNC" && _role == "PF" && sim.IsConnected)
                    {
                        sim.RequestFullCockpitSnapshot();
                    }
                    else if (msg.Type == "COMMAND" && sim.IsConnected)
                    {
                        sim.ExecuteDirectCommand(msg.Command, msg.Value);
                    }
                    else if (msg.Type == "MOD_ACTION" && _role == "PF" && sim.IsConnected)
                    {
                        sim.ExecuteModAction(msg.Command, msg.Value);
                    }
                    else if (msg.Type == "TELEPORT_APPROACH" && _role == "PF" && msg.State != null && sim.IsConnected)
                    {
                        sim.TeleportToApproach(msg.State);
                    }
                    else if (msg.Type == "SIM_BANNER" && sim.IsConnected)
                    {
                        sim.ShowSimText(msg.Message, msg.Color ?? "white", msg.Duration > 0 ? msg.Duration : 4.0f);
                    }
                    else if (msg.Type == "CHECKLIST_STATE")
                    {
                        _overlay?.UpdateChecklist(msg.ActiveTemplate, msg.CheckedIds, msg.DoneCount, msg.TotalCount);
                    }
                }
            }
        }

        private static async Task SendJsonAsync(NetMessage msg, CancellationToken ct)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open) return;

            byte[] bytes = Encoding.UTF8.GetBytes(JsonCodec.Serialize(msg));
            await SendLock.WaitAsync(ct);
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
            }
            catch { }
            finally { SendLock.Release(); }
        }

        private static bool HasFlag(string[] args, string flag)
        {
            foreach (var a in args)
                if (a.Equals(flag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string GetArg(string[] args, string flag)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        private static string Prompt(string label, string fallback)
        {
            Console.Write($"{label} [{fallback}]: ");
            string val = Console.ReadLine();
            return string.IsNullOrWhiteSpace(val) ? fallback : val.Trim();
        }
    }
}
