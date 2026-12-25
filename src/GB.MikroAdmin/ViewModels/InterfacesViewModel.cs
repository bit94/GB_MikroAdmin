using System.Collections.ObjectModel;
using System.Windows.Input;
using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using GB.MikroAdmin.Services;

namespace GB.MikroAdmin.ViewModels;

/// <summary>Estado de las interfaces del router.</summary>
public sealed class InterfacesViewModel : PageViewModel
{
    private readonly IRouterService _router;

    public InterfacesViewModel(IRouterService router, ConnectionState connection, IDiagnosticLog log)
        : base(connection, log)
    {
        _router = router;
        RefreshCommand = new AsyncCommand(RefreshAsync);
    }

    public ObservableCollection<RouterInterface> Interfaces { get; } = [];

    public string Summary => Interfaces.Count == 0
        ? "Sin datos de interfaces."
        : $"{Interfaces.Count(i => i.Running)}/{Interfaces.Count} activas";

    public ICommand RefreshCommand { get; }

    public Task RefreshAsync() => RunAsync(async () =>
    {
        if (!await EnsureConnectedAsync())
            return;

        var interfaces = await _router.GetInterfacesAsync();
        Interfaces.Clear();
        foreach (var item in interfaces)
            Interfaces.Add(item);

        Raise(nameof(Summary));
    });
}
