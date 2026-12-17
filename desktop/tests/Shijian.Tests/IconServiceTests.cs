using System.IO;
using Shijian.App.Services;
using Xunit;

namespace Shijian.Tests;

public sealed class IconServiceTests
{
    [Fact]
    public async Task VirtualRecycleBinLoadsABitmap()
    {
        var service = new IconService();
        var icon = await service.GetAsync("shell:RecycleBinFolder").WaitAsync(TimeSpan.FromSeconds(15));
        Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(icon);
        Assert.Same(icon, service.Peek("shell:RecycleBinFolder"));
    }

    [Fact]
    public async Task EvictingOneIconKeepsTheOtherCachedIcons()
    {
        var service = new IconService();
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        for (var i = 0; i <= 96; i++)
        {
            await service.GetAsync(Path.Combine(root, $"{i}.txt")).WaitAsync(TimeSpan.FromSeconds(15));
        }

        Assert.Null(service.Peek(Path.Combine(root, "0.txt")));
        Assert.NotNull(service.Peek(Path.Combine(root, "1.txt")));
        Assert.NotNull(service.Peek(Path.Combine(root, "96.txt")));
    }

    [Fact]
    public async Task WorkerWakesForRequestsAfterTheQueueDrains()
    {
        var service = new IconService();
        var path = Path.GetTempPath();

        var first = await service.GetAsync(path).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(first);

        // Let the worker reach Monitor.Wait with an empty queue. Without a pulse the next
        // request is queued but never loaded, which is how every icon disappeared after
        // the caches were released.
        await Task.Delay(300);

        service.Clear();
        var second = await service.GetAsync(path).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(second);
    }
}
