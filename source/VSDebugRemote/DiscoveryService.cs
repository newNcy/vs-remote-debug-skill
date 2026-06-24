using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VSDebugRemote
{
    /// <summary>
    /// UDP 发现服务
    /// 每个 VS 实例启动一个 UDP 监听器，响应来自 CodeBuddy 的发现请求。
    /// 
    /// 协议：
    /// - 探测方发送 UDP 广播到端口 9230，内容为 "VSDEBUG_DISCOVER"
    /// - 所有活着的 VS 实例收到后回复 JSON：
    ///   {"port":9229,"pid":1234,"solutionName":"xxx","solutionPath":"...","url":"ws://localhost:9229/"}
    /// </summary>
    public class DiscoveryService : IDisposable
    {
        /// <summary>
        /// 发现服务固定监听的 UDP 端口（所有实例共享同一端口，使用 SO_REUSEADDR）
        /// </summary>
        public const int DiscoveryPort = 19230;

        /// <summary>
        /// 发现请求的魔术字符串
        /// </summary>
        public const string DiscoverMessage = "VSDEBUG_DISCOVER";

        private UdpClient _udpListener;
        private CancellationTokenSource _cts;
        private Task _listenTask;

        private int _wsPort;
        private int _pid;
        private string _solutionName;
        private string _solutionPath;

        public DiscoveryService(int wsPort, string solutionName = null, string solutionPath = null)
        {
            _wsPort = wsPort;
            _pid = System.Diagnostics.Process.GetCurrentProcess().Id;
            _solutionName = solutionName;
            _solutionPath = solutionPath;
        }

        /// <summary>
        /// 启动 UDP 监听
        /// </summary>
        public void Start()
        {
            _cts = new CancellationTokenSource();

            try
            {
                // 使用 SO_REUSEADDR 允许多个实例监听同一端口
                _udpListener = new UdpClient();
                _udpListener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udpListener.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));

                _listenTask = Task.Run(() => ListenLoop(_cts.Token));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DiscoveryService] Failed to start: {ex.Message}");
            }
        }

        /// <summary>
        /// 更新解决方案信息
        /// </summary>
        public void UpdateSolution(string solutionName, string solutionPath)
        {
            _solutionName = solutionName;
            _solutionPath = solutionPath;
        }

        private async Task ListenLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var result = await _udpListener.ReceiveAsync();
                    var message = Encoding.UTF8.GetString(result.Buffer);

                    if (message.Trim() == DiscoverMessage)
                    {
                        // 构建响应 JSON
                        var response = BuildResponseJson();
                        var responseBytes = Encoding.UTF8.GetBytes(response);

                        // 回复给发送方
                        await _udpListener.SendAsync(responseBytes, responseBytes.Length, result.RemoteEndPoint);
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
                {
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[DiscoveryService] Error: {ex.Message}");
                    // 短暂等待避免紧密循环
                    await Task.Delay(100);
                }
            }
        }

        private string BuildResponseJson()
        {
            // 手动构建 JSON 避免额外依赖
            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append($"\"port\":{_wsPort},");
            sb.Append($"\"pid\":{_pid},");
            sb.Append($"\"solutionName\":{JsonEscape(_solutionName)},");
            sb.Append($"\"solutionPath\":{JsonEscape(_solutionPath)},");
            sb.Append($"\"url\":\"ws://localhost:{_wsPort}/\"");
            sb.Append("}");
            return sb.ToString();
        }

        private string JsonEscape(string value)
        {
            if (value == null) return "null";
            return "\"" + value
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\n", "\\n")
                .Replace("\r", "\\r")
                .Replace("\t", "\\t")
                + "\"";
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _udpListener?.Close();
            _udpListener?.Dispose();
            try { _listenTask?.Wait(1000); } catch { }
            _cts?.Dispose();
        }

        #region 静态工具方法：供 CodeBuddy 端使用

        /// <summary>
        /// 发送 UDP 广播发现所有 VS 实例（静态方法，可独立使用）
        /// </summary>
        /// <param name="timeoutMs">等待响应的超时时间（毫秒）</param>
        /// <returns>所有响应的 JSON 字符串数组</returns>
        public static string[] DiscoverInstances(int timeoutMs = 1000)
        {
            var responses = new System.Collections.Generic.List<string>();

            using (var udp = new UdpClient())
            {
                udp.EnableBroadcast = true;
                udp.Client.ReceiveTimeout = timeoutMs;

                // 发送广播
                var msg = Encoding.UTF8.GetBytes(DiscoverMessage);
                udp.Send(msg, msg.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));

                // 收集响应
                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        var remoteEp = new IPEndPoint(IPAddress.Any, 0);
                        var data = udp.Receive(ref remoteEp);
                        var response = Encoding.UTF8.GetString(data);
                        if (response.StartsWith("{"))
                        {
                            responses.Add(response);
                        }
                    }
                    catch (SocketException)
                    {
                        break; // 超时，没有更多响应
                    }
                }
            }

            return responses.ToArray();
        }

        #endregion
    }
}
