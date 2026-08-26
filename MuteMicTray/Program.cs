using MuteMicTray.Services;

namespace MuteMicTray;

internal static class Program
{
    private const string InstanceMutexName = "Local\\MuteMicTray.34D15D0B-8FB5-49D5-8A9D-70D176853F37";

    [STAThread]
    private static int Main()
    {
        Mutex? mutex = null;
        bool ownsMutex = false;

        try
        {
            ownsMutex = TryAcquireInstance(out mutex);
            if (!ownsMutex)
            {
                return 0;
            }

            ApplicationConfiguration.Initialize();
            using TrayApplicationContext context = new();
            Application.Run(context);
            return 0;
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "MuteMicTray terminated unexpectedly.");
            ShowFatalError(exception);
            return 1;
        }
        finally
        {
            if (ownsMutex && mutex is not null)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch (ApplicationException exception)
                {
                    Logger.Error(exception, "Failed to release the instance mutex.");
                }
            }

            mutex?.Dispose();
        }
    }

    private static bool TryAcquireInstance(out Mutex? mutex)
    {
        mutex = new Mutex(false, InstanceMutexName);
        try
        {
            if (mutex.WaitOne(0))
            {
                return true;
            }
        }
        catch (AbandonedMutexException)
        {
            return true;
        }

        mutex.Dispose();
        mutex = null;
        return false;
    }

    private static void ShowFatalError(Exception exception)
    {
        try
        {
            MessageBox.Show(
                $"MuteMicTray could not continue.{Environment.NewLine}{Environment.NewLine}{exception.Message}",
                "MuteMicTray error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch (Exception messageBoxException)
        {
            Logger.Error(messageBoxException, "Failed to show the fatal error dialog.");
        }
    }
}
