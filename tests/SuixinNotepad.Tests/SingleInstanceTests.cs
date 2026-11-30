using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using SuixinNotepad.Core;
using Xunit;

namespace SuixinNotepad.Tests
{
    public class SingleInstanceTests
    {
        [Fact]
        public void 后启动实例把完整文件路径交给已运行实例()
        {
            string name = "SuixinNotepad.Test." + Guid.NewGuid().ToString("N");
            string[] paths = { @"D:\临时文件\日志.txt", @"D:\临时文件\另一份记录.md" };
            string[]? received = null;
            using (var delivered = new ManualResetEventSlim())
            using (SingleInstance instance = SingleInstance.TryAcquire(name, name)!)
            {
                instance.Listen(files =>
                {
                    received = files;
                    delivered.Set();
                });

                Assert.True(SingleInstance.SendToRunningInstance(paths, name));
                Assert.True(delivered.Wait(TimeSpan.FromSeconds(5)));
                Assert.Equal(paths, received);
            }
        }

        [Fact]
        public void 下一实例可以取得仍有其他句柄的互斥体()
        {
            string name = "SuixinNotepad.Test." + Guid.NewGuid().ToString("N");
            using (SingleInstance instance = SingleInstance.TryAcquire(name, name)!)
            using (Mutex handle = Mutex.OpenExisting(name))
            {
                instance.Dispose();
                using (SingleInstance? next = SingleInstance.TryAcquire(name, name))
                    Assert.NotNull(next);
            }
        }

        [Fact]
        public async Task 关闭时取消尚未读完的文件交接并释放管道()
        {
            string name = "SuixinNotepad.Test." + Guid.NewGuid().ToString("N");
            using (var close = new ManualResetEventSlim())
            {
                Task owner = Task.Factory.StartNew(() =>
                {
                    using (SingleInstance instance = SingleInstance.TryAcquire(name, name)!)
                    {
                        instance.Listen(_ => throw new InvalidOperationException("未完成的请求被交给窗口。"));
                        if (!close.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("未收到关闭信号。");
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                bool exitedBeforeClient;
                using (var client = new NamedPipeClientStream(".", name, PipeDirection.Out))
                {
                    try
                    {
                        client.Connect(5000);
                        client.WriteByte(1);
                        client.WaitForPipeDrain();
                        close.Set();
                        exitedBeforeClient = await Task.WhenAny(owner, Task.Delay(TimeSpan.FromSeconds(2))) == owner;
                    }
                    finally
                    {
                        close.Set();
                    }
                }

                Assert.Same(owner, await Task.WhenAny(owner, Task.Delay(TimeSpan.FromSeconds(5))));
                await owner;
                Assert.True(exitedBeforeClient);
                using (SingleInstance? next = SingleInstance.TryAcquire(name, name))
                using (var server = new NamedPipeServerStream(name, PipeDirection.In, 1))
                    Assert.NotNull(next);
            }
        }
    }
}
