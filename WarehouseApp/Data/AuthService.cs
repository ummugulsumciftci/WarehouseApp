using System.Data;
using System.Security.Cryptography;
using System.Text;
using Oracle.ManagedDataAccess.Client;

namespace WarehouseApp.Data;

public static class AuthService
{
    // SHA-256 of "username:password" (same formula as STANDARD_HASH in the SQL script)
    public static string HashPassword(string username, string password) =>
        Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(username.Trim().ToLowerInvariant() + ":" + password)));

    public static bool Login(string username, string password)
    {
        const string sql = @"
            SELECT user_id, username, full_name, role
            FROM app_users
            WHERE LOWER(username) = LOWER(:username)
              AND password_hash = :hash
              AND is_active = 1";

        DataTable dt = DatabaseHelper.ExecuteQuery(sql,
            new OracleParameter("username", username.Trim()),
            new OracleParameter("hash", HashPassword(username, password)));

        if (dt.Rows.Count == 0) return false;

        DataRow r = dt.Rows[0];
        Session.Start(Convert.ToInt32(r["USER_ID"]), r["USERNAME"].ToString()!,
                      r["FULL_NAME"].ToString()!, r["ROLE"].ToString()!);
        return true;
    }
}