using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VSDebugRemote.Models;

namespace VSDebugRemote
{
    /// <summary>
    /// 内嵌WebSocket服务器
    /// 基于HttpListener + System.Net.WebSockets实现
    /// 不依赖第三方WebSocket库
    /// </summary>
    public class WebSocketServer
    {
        private readonly int _port;
        private readonly MessageHandler _handler;
        private HttpListener _httpListener;
        private CancellationTokenSource _cts;
        private readonly ConcurrentDictionary<string, WebSocket> _clients = new ConcurrentDictionary<string, WebSocket>();

        public WebSocketServer(int port, MessageHandler handler)
        {
            _port = port;
            _handler = handler;
        }

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _httpListener = new HttpListener();
            _httpListener.Prefixes.Add($"http://localhost:{_port}/");

            try
            {
                _httpListener.Start();
                Task.Run(() => AcceptConnectionsAsync(_cts.Token));
            }
            catch (HttpListenerException ex)
            {
                // 端口被占用时的处理
                VSDebugRemotePackage.Instance?.Log($"[ERROR] Failed to start WebSocket server on port {_port}: {ex.Message}");
                VSDebugRemotePackage.Instance?.Log($"[INFO] Try running: netsh http add urlacl url=http://localhost:{_port}/ user=Everyone");
            }
        }

        public void Stop()
        {
            _cts?.Cancel();

            foreach (var client in _clients.Values)
            {
                try
                {
                    client.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server shutting down",
                        CancellationToken.None).Wait(1000);
                }
                catch { }
            }
            _clients.Clear();

            try { _httpListener?.Stop(); } catch { }
        }

        private async Task AcceptConnectionsAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var context = await _httpListener.GetContextAsync();

                    if (context.Request.IsWebSocketRequest)
                    {
                        var wsContext = await context.AcceptWebSocketAsync(null);
                        var clientId = Guid.NewGuid().ToString("N").Substring(0, 8);
                        _clients[clientId] = wsContext.WebSocket;

                        VSDebugRemotePackage.Instance?.Log($"[CONNECTED] Client {clientId} connected.");

                        _ = Task.Run(() => HandleClientAsync(clientId, wsContext.WebSocket, ct));
                    }
                    else
                    {
                        // 非WebSocket请求，返回简单状态页
                        await HandleHttpRequestAsync(context);
                    }
                }
                catch (ObjectDisposedException) { break; }
                catch (HttpListenerException) { break; }
                catch (Exception ex)
                {
                    VSDebugRemotePackage.Instance?.Log($"[ERROR] Accept error: {ex.Message}");
                }
            }
        }

        private async Task HandleClientAsync(string clientId, WebSocket ws, CancellationToken ct)
        {
            var buffer = new byte[8192];

            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", ct);
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        // 处理可能分片的消息
                        var messageBuilder = new StringBuilder();
                        messageBuilder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));

                        while (!result.EndOfMessage)
                        {
                            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                            messageBuilder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                        }

                        var message = messageBuilder.ToString();
                        VSDebugRemotePackage.Instance?.Log($"[RECV] {clientId}: {message}");

                        // 处理消息并返回响应
                        var response = await _handler.HandleMessageAsync(message);
                        var responseBytes = Encoding.UTF8.GetBytes(response);

                        VSDebugRemotePackage.Instance?.Log($"[SEND] {clientId}: {response}");

                        await ws.SendAsync(new ArraySegment<byte>(responseBytes),
                            WebSocketMessageType.Text, true, ct);
                    }
                }
            }
            catch (WebSocketException) { }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                VSDebugRemotePackage.Instance?.Log($"[ERROR] Client {clientId}: {ex.Message}");
            }
            finally
            {
                _clients.TryRemove(clientId, out _);
                VSDebugRemotePackage.Instance?.Log($"[DISCONNECTED] Client {clientId}.");
            }
        }

        /// <summary>
        /// 广播调试事件到所有连接的客户端
        /// </summary>
        public void BroadcastEvent(string eventName, object data)
        {
            var debugEvent = new DebugEvent
            {
                Event = eventName,
                Data = data
            };

            var json = JsonConvert.SerializeObject(debugEvent, Formatting.None,
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            var bytes = Encoding.UTF8.GetBytes(json);

            foreach (var kvp in _clients)
            {
                try
                {
                    if (kvp.Value.State == WebSocketState.Open)
                    {
                        kvp.Value.SendAsync(new ArraySegment<byte>(bytes),
                            WebSocketMessageType.Text, true, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                }
                catch
                {
                    _clients.TryRemove(kvp.Key, out _);
                }
            }

            VSDebugRemotePackage.Instance?.Log($"[EVENT] {eventName} → {_clients.Count} clients");
        }

        /// <summary>
        /// 处理普通HTTP请求（状态页）
        /// </summary>
        private async Task HandleHttpRequestAsync(HttpListenerContext context)
        {
            var response = context.Response;
            string html;

            if (context.Request.Url.AbsolutePath == "/health")
            {
                response.ContentType = "application/json";
                html = JsonConvert.SerializeObject(new
                {
                    status = "ok",
                    service = "VSDebugRemote",
                    port = _port,
                    clients = _clients.Count,
                    version = "1.0.0"
                });
            }
            else
            {
                response.ContentType = "text/html";
                html = $@"<html><body>
<h1>VS Debug Remote</h1>
<p>WebSocket server running on port {_port}</p>
<p>Connected clients: {_clients.Count}</p>
<p>Connect via: <code>ws://localhost:{_port}/</code></p>
<h2>Available Methods</h2>
<ul>
<li>start_debugging</li>
<li>stop_debugging</li>
<li>step_over</li>
<li>step_into</li>
<li>step_out</li>
<li>continue_execution</li>
<li>restart_debugging</li>
<li>add_breakpoint</li>
<li>remove_breakpoint</li>
<li>clear_all_breakpoints</li>
<li>list_breakpoints</li>
<li>get_variables_values</li>
<li>evaluate_expression</li>
<li>get_session_info</li>
<li>get_call_stack</li>
</ul>
</body></html>";
            }

            var buffer = Encoding.UTF8.GetBytes(html);
            response.ContentLength64 = buffer.Length;
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            response.Close();
        }
    }
}
