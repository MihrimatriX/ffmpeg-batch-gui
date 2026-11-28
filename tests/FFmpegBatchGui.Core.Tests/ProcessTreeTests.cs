using System.Diagnostics;
using FFmpegBatchGui.Core.Processes;

namespace FFmpegBatchGui.Core.Tests;

/// <summary>
/// FFmpeg, Chocolatey ya da Scoop ile kurulduğunda PATH'teki ffmpeg.exe asıl programı çocuk süreç olarak
/// çalıştıran bir aracıdır. Duraklatma yalnızca aracıyı dondurursa dönüştürme arkada sürer.
/// </summary>
public class ProcessTreeTests
{
    private static bool AllThreadsSuspended(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var threads = p.Threads.Cast<ProcessThread>().ToList();
            return threads.Count > 0 && threads.All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    private static async Task<bool> Eventually(Func<bool> condition, int seconds = 5)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    [Fact]
    public async Task Pausing_a_wrapper_process_also_pauses_the_program_it_started()
    {
        if (!OperatingSystem.IsWindows()) return; // süreç ağacı yalnızca Windows'ta taranır

        // cmd, ping'i çocuk süreç olarak çalıştırıp bekler: aracı programın yaptığının aynısı
        using var wrapper = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            IReadOnlyList<int> found = [];
            Assert.True(await Eventually(() => (found = ProcessTree.Descendants(wrapper)).Count > 0), "Çocuk süreç bulunamadı.");
            Assert.DoesNotContain(wrapper.Id, found);
            Assert.DoesNotContain(Environment.ProcessId, found);

            var ping = found.Single(id =>
            {
                try { using var p = Process.GetProcessById(id); return p.ProcessName.Equals("PING", StringComparison.OrdinalIgnoreCase); }
                catch (ArgumentException) { return false; }
            });

            Assert.True(ProcessSuspender.Suspend(wrapper));
            Assert.True(await Eventually(() => AllThreadsSuspended(ping)), "Çocuk süreç duraklatılmadı.");

            Assert.True(ProcessSuspender.Resume(wrapper));
            Assert.True(await Eventually(() => !AllThreadsSuspended(ping)), "Çocuk süreç devam ettirilmedi.");
        }
        finally
        {
            try { wrapper.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }
    }
}
