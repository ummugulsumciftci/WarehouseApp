using System.Data;
using Oracle.ManagedDataAccess.Client;

namespace WarehouseApp.Data;

public static class DatabaseHelper
{
    private const string ConnectionString =
        "User Id=warehouse;Password=warehouse123;Data Source=localhost:1521/FREEPDB1;";

    // Every connection tells Oracle which application user is working (CLIENT_IDENTIFIER).
    // The stock audit trigger (functionality 14) reads this value.
    public static OracleConnection GetConnection()
    {
        var conn = new OracleConnection(ConnectionString);
        conn.StateChange += (_, e) =>
        {
            if (e.CurrentState != ConnectionState.Open) return;

            string appUser = string.IsNullOrEmpty(Session.Username) ? "anonymous" : Session.Username;
            using var cmd = new OracleCommand("BEGIN DBMS_SESSION.SET_IDENTIFIER(:appUser); END;", conn);
            cmd.Parameters.Add(new OracleParameter("appUser", appUser));
            cmd.ExecuteNonQuery();
        };
        return conn;
    }

    // For SELECT queries: returns the result as a DataTable
    public static DataTable ExecuteQuery(string sql, params OracleParameter[] parameters)
    {
        using var conn = GetConnection();
        using var cmd = new OracleCommand(sql, conn) { BindByName = true };
        cmd.Parameters.AddRange(parameters);

        using var adapter = new OracleDataAdapter(cmd);
        var table = new DataTable();
        adapter.Fill(table);
        return table;
    }

    // For INSERT / UPDATE / DELETE: returns the number of affected rows
    public static int ExecuteNonQuery(string sql, params OracleParameter[] parameters)
    {
        using var conn = GetConnection();
        conn.Open();
        using var cmd = new OracleCommand(sql, conn) { BindByName = true };
        cmd.Parameters.AddRange(parameters);
        return cmd.ExecuteNonQuery();
    }
}