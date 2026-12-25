using System.Windows.Input;
using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;
using GB.MikroAdmin.Views;

namespace GB.MikroAdmin.ViewModels;

public sealed class MainMenuViewModel : PageViewModel
{
    private readonly TicketExpiryMonitor _monitor;

    public MainMenuViewModel(ConnectionState connection, TicketExpiryMonitor monitor, IDiagnosticLog log)
        : base(connection, log)
    {
        _monitor = monitor;
        GoToInterfacesCommand = new AsyncCommand(() => NavigateAsync(Routes.Interfaces));
        GoToUsersCommand = new AsyncCommand(() => NavigateAsync(Routes.Users));
        GoToGenerateCommand = new AsyncCommand(() => NavigateAsync(Routes.Generate));
        GoToProfilesCommand = new AsyncCommand(() => NavigateAsync(Routes.Profiles));
        GoToHistoryCommand = new AsyncCommand(() => NavigateAsync(Routes.History));
        GoToGuideCommand = new AsyncCommand(() => Shell.Current.GoToAsync(Routes.Guide));
        DisconnectCommand = new AsyncCommand(async () =>
        {
            // Primero se detiene la vigilancia para que no consulte el router mientras se cierra.
            await _monitor.StopAsync();
            var host = Connection.Display;
            await Connection.DisconnectAsync();
            await LogAsync("sesión", $"Desconectado de {host}.");
            await Shell.Current.GoToAsync(Routes.LoginRoot);
        });
    }

    public ICommand GoToInterfacesCommand { get; }
    public ICommand GoToUsersCommand { get; }
    public ICommand GoToGenerateCommand { get; }
    public ICommand GoToProfilesCommand { get; }
    public ICommand GoToHistoryCommand { get; }
    public ICommand GoToGuideCommand { get; }
    public ICommand DisconnectCommand { get; }

    private Task NavigateAsync(string route) => Connection.IsConnected
        ? Shell.Current.GoToAsync(route)
        : Connection.HandleConnectionLostAsync();
}
