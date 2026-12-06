namespace WarehouseApp.Data;

// Holds the user who is currently logged in
public static class Session
{
    public static int UserId { get; private set; }
    public static string Username { get; private set; } = "";
    public static string FullName { get; private set; } = "";
    public static string Role { get; private set; } = "";

    public static bool IsAdmin => Role == "ADMIN";

    public static void Start(int userId, string username, string fullName, string role)
    {
        UserId = userId;
        Username = username;
        FullName = fullName;
        Role = role;
    }

    public static void End()
    {
        UserId = 0;
        Username = FullName = Role = "";
    }
}