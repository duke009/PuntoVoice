using PuntoVoice.App.Services;
using WinFormsApplication = System.Windows.Forms.Application;

namespace PuntoVoice.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();

        using var singleInstance = new SingleInstanceGuard();
        if (!singleInstance.IsFirstInstance)
        {
            singleInstance.SignalExistingInstance();
            return;
        }

        AppComposition? composition = null;
        TrayApplicationContext? context = null;

        try
        {
            composition = new AppComposition();
            context = new TrayApplicationContext(composition, singleInstance);
            singleInstance.StartListening(context.ShowSettings);
            WinFormsApplication.Run(context);
        }
        catch (Exception ex)
        {
            try
            {
                composition?.Logger.Error("Критическая ошибка приложения.", ex);
            }
            catch
            {
            }

            MessageBox.Show(
                "Не удалось запустить PuntoVoice:\n\n" + ex.Message,
                "PuntoVoice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            context?.Dispose();
            composition?.Dispose();
        }
    }
}
