using System.Windows;
using WarehouseApp.Data;

namespace WarehouseApp;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => txtUsername.Focus();
    }

    private void BtnLogin_Click(object sender, RoutedEventArgs e)
    {
        txtError.Text = "";
        if (string.IsNullOrWhiteSpace(txtUsername.Text) || txtPassword.Password.Length == 0)
        {
            txtError.Text = "Please enter username and password.";
            return;
        }

        try
        {
            if (AuthService.Login(txtUsername.Text, txtPassword.Password))
            {
                new MainWindow().Show();
                Close();
            }
            else
            {
                txtError.Text = "Invalid username or password, or the account is disabled.";
                txtPassword.Clear();
            }
        }
        catch (Exception ex)
        {
            txtError.Text = "Database error: " + ex.Message;
        }
    }
}