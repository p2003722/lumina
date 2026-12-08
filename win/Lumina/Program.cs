using System;
using System.Threading;
using Lumina.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace Lumina;

public static class Program
{
    private const string MutexName = @"Global\Lumina_Windows_SingleInstance";

    [STAThread]
    public static int Main(string[] args)
    {
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                return SelfTestRunner.Run();
            }
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            TrayIconManager.BroadcastActivateExisting();
            return 0;
        }

        ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }
}
