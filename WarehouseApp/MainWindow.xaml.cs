using System.Windows;
using System.Windows.Controls;
using WarehouseApp.Data;

namespace WarehouseApp;

public partial class MainWindow : Window
{
    // The only tabs a regular USER can see. Every other tab is admin-only.
    private static readonly string[] UserTabs =
    { "Stock Search", "Critical Stock", "Transfers", "Shipments", "Stock Audit" };

    public MainWindow()
    {
        InitializeComponent();
        txtCurrentUser.Text = $"Logged in as: {Session.FullName} ({Session.Username})  |  Role: {Session.Role}";
        ApplyRolePermissions();
    }

    private void ApplyRolePermissions()
    {
        if (Session.IsAdmin) return;

        foreach (TabItem tab in mainTabs.Items)
        {
            if (!UserTabs.Contains(tab.Header?.ToString()))
                tab.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnLogout_Click(object sender, RoutedEventArgs e)
    {
        Session.End();
        new LoginWindow().Show();
        Close();
    }
}