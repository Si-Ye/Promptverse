using System.Reflection;
using System.Runtime.InteropServices;
using Cotabby.Win32.Input;

namespace Cotabby.Inference.Tests;

public sealed class ThreadMessageTests
{
    [Fact]
    public async Task HookThreadMessagesReachAnOwnedQueueAndRejectANonexistentThread()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var message = Marshal.AllocHGlobal(64);
            try
            {
                // Create only this thread's queue; do not install a hook or send physical input.
                PeekMessage(message, IntPtr.Zero, 0, 0, 0);
                var post = typeof(KeyboardHook).Assembly.GetType("Cotabby.Win32.Interop.NativeMethods")!
                    .GetMethod("PostThreadMessage", BindingFlags.Public | BindingFlags.Static)!;
                const uint probe = 0x85a5;
                Assert.True((bool)post.Invoke(null, [GetCurrentThreadId(), probe, IntPtr.Zero, IntPtr.Zero])!);
                Assert.True(PeekMessage(message, IntPtr.Zero, probe, probe, 1));
                Assert.Equal(probe, (uint)Marshal.ReadInt32(message, IntPtr.Size));
                Assert.False((bool)post.Invoke(null, [uint.MaxValue, probe, IntPtr.Zero, IntPtr.Zero])!);
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { Marshal.FreeHGlobal(message); }
        }) { IsBackground = true };
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(IntPtr message, IntPtr window, uint first, uint last, uint remove);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
