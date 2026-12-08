using System.Data;
using Oracle.ManagedDataAccess.Client;

namespace WarehouseApp.Data;

// Executes a transfer request as ONE atomic database transaction.
public static class TransferService
{
    /// <returns>The ID of the created shipment.</returns>
    public static int ExecuteTransfer(int requestId, bool simulateFailure = false)
    {
        using var conn = DatabaseHelper.GetConnection();
        conn.Open();
        using OracleTransaction tx = conn.BeginTransaction();

        // Helper: every command runs on the same connection and transaction
        OracleCommand Cmd(string sql)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.BindByName = true;
            cmd.Transaction = tx;
            return cmd;
        }

        try
        {
            // 1) Read and LOCK the request (FOR UPDATE prevents double execution)
            int sourceId, destId, productId, quantity;
            using (var cmd = Cmd(@"
                SELECT source_branch_id, dest_branch_id, product_id, quantity
                FROM transfer_requests
                WHERE request_id = :id AND status = 'Pending'
                FOR UPDATE"))
            {
                cmd.Parameters.Add(new OracleParameter("id", requestId));
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("Request not found or it is no longer pending.");

                sourceId = Convert.ToInt32(reader.GetValue(0));
                destId = Convert.ToInt32(reader.GetValue(1));
                productId = Convert.ToInt32(reader.GetValue(2));
                quantity = Convert.ToInt32(reader.GetValue(3));
            }

            // 2) Functionality 15: PL/SQL procedure checks availability and decreases the source stock
            using (var cmd = Cmd("check_and_decrease_stock"))
            {
                cmd.CommandType = CommandType.StoredProcedure;
                cmd.Parameters.Add(new OracleParameter("p_branch_id", sourceId));
                cmd.Parameters.Add(new OracleParameter("p_product_id", productId));
                cmd.Parameters.Add(new OracleParameter("p_quantity", quantity));
                try
                {
                    cmd.ExecuteNonQuery();
                }
                catch (OracleException ex) when (ex.Number >= 20000 && ex.Number <= 20999)
                {
                    // Business error raised with RAISE_APPLICATION_ERROR -> show only its text
                    throw new InvalidOperationException(CleanOracleMessage(ex));
                }
            }

            // Demo: fail AFTER the source was decreased, to show that ROLLBACK undoes it
            if (simulateFailure)
                throw new InvalidOperationException("Simulated error after decreasing the source stock.");

            // 3) Increase destination stock (INSERT if the row does not exist yet)
            using (var cmd = Cmd(@"
                UPDATE stock SET quantity = quantity + :qty
                WHERE branch_id = :dest AND product_id = :pid"))
            {
                cmd.Parameters.Add(new OracleParameter("qty", quantity));
                cmd.Parameters.Add(new OracleParameter("dest", destId));
                cmd.Parameters.Add(new OracleParameter("pid", productId));

                if (cmd.ExecuteNonQuery() == 0)
                {
                    using var insert = Cmd(@"
                        INSERT INTO stock (branch_id, product_id, quantity)
                        VALUES (:dest, :pid, :qty)");
                    insert.Parameters.Add(new OracleParameter("dest", destId));
                    insert.Parameters.Add(new OracleParameter("pid", productId));
                    insert.Parameters.Add(new OracleParameter("qty", quantity));
                    insert.ExecuteNonQuery();
                }
            }

            // 4) INSERT the shipment record (ID from sequence)
            int shipmentId;
            using (var cmd = Cmd("SELECT seq_shipments.NEXTVAL FROM dual"))
            {
                shipmentId = Convert.ToInt32(cmd.ExecuteScalar());
            }
            using (var cmd = Cmd(@"
                INSERT INTO shipments (shipment_id, request_id, status, shipped_date)
                VALUES (:sid, :rid, 'Prepared', SYSDATE)"))
            {
                cmd.Parameters.Add(new OracleParameter("sid", shipmentId));
                cmd.Parameters.Add(new OracleParameter("rid", requestId));
                cmd.ExecuteNonQuery();
            }

            // 5) Mark the request as completed
            using (var cmd = Cmd("UPDATE transfer_requests SET status = 'Completed' WHERE request_id = :id"))
            {
                cmd.Parameters.Add(new OracleParameter("id", requestId));
                cmd.ExecuteNonQuery();
            }

            // 6) Everything succeeded -> make it permanent
            tx.Commit();
            return shipmentId;
        }
        catch
        {
            // Any error -> undo ALL changes made in this transaction
            tx.Rollback();
            throw;
        }
    }

    // "ORA-20001: Insufficient stock ...\nORA-06512: at ..." -> "Insufficient stock ..."
    private static string CleanOracleMessage(OracleException ex)
    {
        string firstLine = ex.Message.Split('\n')[0];
        int colon = firstLine.IndexOf(": ", StringComparison.Ordinal);
        return colon >= 0 ? firstLine[(colon + 2)..].Trim() : firstLine.Trim();
    }
}