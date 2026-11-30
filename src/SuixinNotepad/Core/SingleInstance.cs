using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SuixinNotepad.Core
{
    /// <summary>
    /// 单实例：同一用户会话只运行一个随心记事本。后启动的进程把要打开的文件
    /// 通过命名管道交给已运行的实例后退出，避免两个进程同时改写会话与文件。
    /// </summary>
    internal sealed class SingleInstance : IDisposable
    {
        private const string MutexName = "SuixinNotepad.Running";
        private const int ReceiveTimeout = 4000;
        // Windows 命令行最多 32767 个 UTF-16 代码单元。
        private const int MaxRequestBytes = 128 * 1024;

        private readonly Mutex mutex;
        private readonly string pipeName;
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private Task? listener;
        private bool disposed;

        private SingleInstance(Mutex mutex, string pipeName)
        {
            this.mutex = mutex;
            this.pipeName = pipeName;
        }

        /// <summary>取得单实例所有权；已有实例在运行时返回 null。</summary>
        public static SingleInstance? TryAcquire() => TryAcquire(MutexName, PipeName());

        internal static SingleInstance? TryAcquire(string mutexName, string pipeName)
        {
            var mutex = new Mutex(false, mutexName);
            try
            {
                if (mutex.WaitOne(0)) return new SingleInstance(mutex, pipeName);
            }
            catch (AbandonedMutexException)
            {
                return new SingleInstance(mutex, pipeName);
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
            mutex.Dispose();
            return null;
        }

        /// <summary>把文件列表交给已运行的实例。返回 false 表示对方没有响应。</summary>
        public static bool SendToRunningInstance(string[] paths) => SendToRunningInstance(paths, PipeName());

        internal static bool SendToRunningInstance(string[] paths, string pipeName)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
                {
                    client.Connect(5000);
                    if (GetNamedPipeServerProcessId(client.SafePipeHandle, out int processId)) AllowSetForegroundWindow(processId);
                    byte[] payload = Encoding.UTF8.GetBytes(string.Join("\n", paths));
                    client.Write(payload, 0, payload.Length);
                    client.Flush();
                }
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// 开始监听。收到的文件列表在后台回调，调用方负责切回界面线程。
        /// </summary>
        public void Listen(Action<string[]> onReceived)
        {
            listener = Task.Run(() => ListenLoop(onReceived));
        }

        private async Task ListenLoop(Action<string[]> onReceived)
        {
            CancellationToken shutdown = stopping.Token;
            while (!shutdown.IsCancellationRequested)
            {
                NamedPipeServerStream server;
                try
                {
                    server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 管道名被其他进程占用：无法再接收文件，其他实例会提示“没有响应”
                    Trace.WriteLine("无法建立单实例管道：" + ex.Message);
                    return;
                }

                using (server)
                {
                    try
                    {
                        await server.WaitForConnectionAsync(shutdown).ConfigureAwait(false);
                        using (var receive = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
                        {
                            receive.CancelAfter(ReceiveTimeout);
                            string[] paths = await ReceivePaths(server, receive.Token).ConfigureAwait(false);
                            if (!shutdown.IsCancellationRequested) onReceived(paths);
                        }
                    }
                    catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex) when (ex is IOException || ex is OperationCanceledException)
                    {
                        // 单次请求读取失败，继续等待下一个。
                        Trace.WriteLine("接收其他实例的文件列表失败：" + ex.Message);
                    }
                }
            }
        }

        private static async Task<string[]> ReceivePaths(Stream server, CancellationToken cancellation)
        {
            using (var data = new MemoryStream())
            {
                var buffer = new byte[4096];
                int count;
                while ((count = await server.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false)) != 0)
                {
                    if (data.Length + count > MaxRequestBytes) throw new IOException("单实例请求过大。");
                    data.Write(buffer, 0, count);
                }
                string text = Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length);
                return text.Length == 0 ? Array.Empty<string>() : text.Split('\n');
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                // 监听完全退出后，下一实例才能取得互斥体并建立同名管道。
                stopping.Cancel();
                listener?.GetAwaiter().GetResult();
            }
            finally
            {
                stopping.Dispose();
                mutex.ReleaseMutex();
                mutex.Dispose();
            }
        }

        private static string PipeName()
        {
            using (Process process = Process.GetCurrentProcess())
                return "SuixinNotepad." + Environment.UserName + "." + process.SessionId;
        }

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int processId);
    }
}
