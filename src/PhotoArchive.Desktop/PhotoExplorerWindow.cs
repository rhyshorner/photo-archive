using Avalonia.Controls;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal sealed class PhotoExplorerWindow : Window
{
    internal static Task OpenAsync(Window owner, SqliteCatalogue store, Guid? person = null, Guid? eventId = null, Guid? albumId = null)
    {
        // All modal entry points belong to the same workspace window.
        WindowBase? root = owner;
        while (root is not null and not MainWindow) root = root.Owner;
        if (root is not MainWindow main || !ReferenceEquals(main.Model.Descriptions, store))
            throw new InvalidOperationException("Photo explorer requires its owning workspace.");
        var gallery = new PhotoGallery(main, store, person, eventId, albumId);
        var window = new PhotoExplorerWindow
        {
            Title = "Photo explorer", Width = 1150, Height = 800, MinWidth = 660, MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var back = SetupHelp.Back(window, "Back to collection");
        DockPanel.SetDock(back, Dock.Top);
        window.Content = new DockPanel { Margin = new Avalonia.Thickness(12), Children = { back, gallery } };
        window.Opened += async (_, _) => await gallery.StartAsync();
        window.Closed += (_, _) => gallery.Dispose();
        return window.ShowDialog(owner);
    }
}
