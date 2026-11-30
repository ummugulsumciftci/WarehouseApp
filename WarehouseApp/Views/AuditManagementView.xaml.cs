using System.Data;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Oracle.ManagedDataAccess.Client;
using WarehouseApp.Data;

namespace WarehouseApp.Views;

public partial class AuditManagementView : UserControl
{
    private const string AuditTable = "QUARTERLY_STOCK_AUDIT";
    private const string CacheTable = "HANDHELD_TERMINAL_CACHE";
    private int? _activeSessionId;
    private int? _activeBranchId;
    private int? _lastBranchIdForForm;
    private int? _lastProductIdForForm;

    public AuditManagementView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            LoadBranches();
            LoadProducts();
            LoadAuditRecords();
            LoadAuditObjects();
        };
    }

    private void LoadBranches()
    {
        try
        {
            cmbAuditBranch.ItemsSource = DatabaseHelper.ExecuteQuery(
                "SELECT branch_id, branch_name FROM branches ORDER BY branch_name").DefaultView;
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not load branches: " + ex.Message;
        }
    }

    private void LoadProducts()
    {
        try
        {
            cmbAuditProduct.ItemsSource = DatabaseHelper.ExecuteQuery(
                "SELECT product_id, product_name FROM products ORDER BY product_name").DefaultView;
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not load products: " + ex.Message;
        }
    }

    private void CountSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        int? branchId = cmbAuditBranch.SelectedValue == null
            ? null
            : Convert.ToInt32(cmbAuditBranch.SelectedValue);
        int? productId = cmbAuditProduct.SelectedValue == null
            ? null
            : Convert.ToInt32(cmbAuditProduct.SelectedValue);

        if (branchId != _lastBranchIdForForm || productId != _lastProductIdForForm)
        {
            if (!string.IsNullOrWhiteSpace(txtCountedQuantity.Text))
                txtCountStatus.Text = "The unsaved quantity was cleared because the branch or product changed.";
            txtCountedQuantity.Clear();
            _lastBranchIdForForm = branchId;
            _lastProductIdForForm = productId;
        }

        txtSystemQuantity.Text = "";
        if (branchId == null || productId == null) return;

        try
        {
            DataTable result = DatabaseHelper.ExecuteQuery(@"
                SELECT NVL((SELECT quantity FROM stock
                            WHERE branch_id = :branchId AND product_id = :productId), 0) AS system_quantity
                FROM dual",
                new OracleParameter("branchId", branchId.Value),
                new OracleParameter("productId", productId.Value));

            txtSystemQuantity.Text = $"Current system quantity: {result.Rows[0]["SYSTEM_QUANTITY"]}";
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not read current stock: " + ex.Message;
        }
    }

    private void BtnSaveCount_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionId == null || _activeBranchId == null)
        {
            MessageBox.Show("Start a stock-count session before saving quantities.", "No Active Session",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (cmbAuditBranch.SelectedValue == null || cmbAuditProduct.SelectedValue == null)
        {
            MessageBox.Show("Select a branch and a product first.", "Validation",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Convert.ToInt32(cmbAuditBranch.SelectedValue) != _activeBranchId.Value)
        {
            txtCountStatus.Text = "The selected branch does not match the active stock-count session. Restart the session.";
            ResetActiveSession();
            return;
        }

        if (!int.TryParse(txtCountedQuantity.Text.Trim(), out int countedQuantity) || countedQuantity < 0)
        {
            MessageBox.Show("Counted quantity must be a whole number (0 or more).", "Validation",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        const string sql = @"
            MERGE INTO quarterly_stock_audit a
            USING (
                SELECT s.session_id,
                       s.audit_quarter,
                       s.branch_id,
                       :productForKey AS product_id,
                       NVL((SELECT quantity FROM stock
                            WHERE branch_id = s.branch_id AND product_id = :productForStock), 0) AS system_quantity,
                       :countedQuantity AS counted_quantity
                FROM quarterly_stock_count_sessions s
                WHERE s.session_id = :sessionId
                  AND s.branch_id = :sessionBranchId
                  AND s.status = 'IN_PROGRESS'
            ) v
            ON (a.session_id = v.session_id AND a.product_id = v.product_id)
            WHEN MATCHED THEN UPDATE SET
                a.system_quantity = v.system_quantity,
                a.counted_quantity = v.counted_quantity,
                a.counted_at = SYSDATE
            WHEN NOT MATCHED THEN INSERT
                (audit_id, session_id, audit_quarter, branch_id, product_id,
                 system_quantity, counted_quantity, counted_at)
            VALUES
                (seq_quarterly_stock_audit.NEXTVAL, v.session_id,
                 v.audit_quarter,
                 v.branch_id, v.product_id, v.system_quantity, v.counted_quantity, SYSDATE)";

        try
        {
            using var connection = DatabaseHelper.GetConnection();
            connection.Open();
            using var transaction = connection.BeginTransaction();

            bool sessionIsActive;
            using (var sessionCommand = connection.CreateCommand())
            {
                sessionCommand.Transaction = transaction;
                sessionCommand.BindByName = true;
                sessionCommand.CommandText = @"
                    SELECT branch_id, status
                    FROM quarterly_stock_count_sessions
                    WHERE session_id = :sessionId
                    FOR UPDATE";
                sessionCommand.Parameters.Add(new OracleParameter("sessionId", _activeSessionId.Value));
                using var reader = sessionCommand.ExecuteReader();
                sessionIsActive = reader.Read() &&
                    Convert.ToInt32(reader["BRANCH_ID"]) == _activeBranchId.Value &&
                    string.Equals(Convert.ToString(reader["STATUS"]), "IN_PROGRESS", StringComparison.Ordinal);
            }

            if (!sessionIsActive)
            {
                transaction.Rollback();
                txtCountStatus.Text = "This count session is no longer active. Start or resume a session before saving.";
                ResetActiveSession();
                txtCountedQuantity.Clear();
                return;
            }

            int affectedRows;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.BindByName = true;
                command.CommandText = sql;
                command.Parameters.Add(new OracleParameter("sessionId", _activeSessionId.Value));
                command.Parameters.Add(new OracleParameter("sessionBranchId", _activeBranchId.Value));
                command.Parameters.Add(new OracleParameter("productForKey", Convert.ToInt32(cmbAuditProduct.SelectedValue)));
                command.Parameters.Add(new OracleParameter("productForStock", Convert.ToInt32(cmbAuditProduct.SelectedValue)));
                command.Parameters.Add(new OracleParameter("countedQuantity", countedQuantity));
                affectedRows = command.ExecuteNonQuery();
            }

            if (affectedRows == 0)
            {
                transaction.Rollback();
                txtCountStatus.Text = "This count session is no longer active. Start or resume a session before saving.";
                ResetActiveSession();
                txtCountedQuantity.Clear();
                return;
            }

            transaction.Commit();
            txtCountStatus.Text = "Count saved to the current quarterly audit.";
            txtCountedQuantity.Clear();
            LoadAuditRecords();
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not save count. Create the audit objects first. Details: " + ex.Message;
        }
    }

    private void LoadAuditRecords()
    {
        const string sql = @"
            SELECT a.audit_quarter, a.session_id, b.branch_name, p.product_name,
                   a.system_quantity, a.counted_quantity,
                   a.counted_quantity - a.system_quantity AS discrepancy,
                   a.counted_at
            FROM quarterly_stock_audit a
            JOIN branches b ON b.branch_id = a.branch_id
            JOIN products p ON p.product_id = a.product_id
            ORDER BY a.counted_at DESC";
        try
        {
            dgAuditRecords.ItemsSource = DatabaseHelper.ExecuteQuery(sql).DefaultView;
            LoadAuditSummary();
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            dgAuditRecords.ItemsSource = null;
            dgAuditSummary.ItemsSource = null;
            txtCountStatus.Text = "Audit table is not ready. Open Audit Admin and create the audit objects.";
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not load audit records: " + ex.Message;
        }
    }

    private void LoadAuditSummary()
    {
        const string sql = @"
            SELECT s.audit_quarter, b.branch_name, s.items_counted,
                   s.system_quantity_total, s.counted_quantity_total,
                   s.net_discrepancy, s.total_variance, s.items_with_discrepancy
            FROM quarterly_stock_audit_summary s
            JOIN branches b ON b.branch_id = s.branch_id
            ORDER BY s.audit_quarter DESC, b.branch_name";
        try
        {
            dgAuditSummary.ItemsSource = DatabaseHelper.ExecuteQuery(sql).DefaultView;
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            dgAuditSummary.ItemsSource = null;
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not load the quarterly summary: " + ex.Message;
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => LoadAuditRecords();

    private void BtnStartCount_Click(object sender, RoutedEventArgs e)
    {
        if (cmbAuditBranch.SelectedValue == null)
        {
            MessageBox.Show("Select a branch before starting the count.", "Validation",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        int branchId = Convert.ToInt32(cmbAuditBranch.SelectedValue);
        try
        {
            using var connection = DatabaseHelper.GetConnection();
            connection.Open();
            using var transaction = connection.BeginTransaction();

            // Lock the branch row so simultaneous app instances cannot create two open sessions for it.
            using (var branchCommand = connection.CreateCommand())
            {
                branchCommand.Transaction = transaction;
                branchCommand.BindByName = true;
                branchCommand.CommandText = "SELECT branch_id FROM branches WHERE branch_id = :branchId FOR UPDATE";
                branchCommand.Parameters.Add(new OracleParameter("branchId", branchId));
                if (branchCommand.ExecuteScalar() == null)
                    throw new InvalidOperationException("The selected branch no longer exists.");
            }

            int sessionId;
            bool resumedSession;
            using (var openSessionCommand = connection.CreateCommand())
            {
                openSessionCommand.Transaction = transaction;
                openSessionCommand.BindByName = true;
                openSessionCommand.CommandText = @"
                    SELECT session_id FROM quarterly_stock_count_sessions
                    WHERE branch_id = :branchId AND status = 'IN_PROGRESS'
                    ORDER BY started_at DESC";
                openSessionCommand.Parameters.Add(new OracleParameter("branchId", branchId));
                using var reader = openSessionCommand.ExecuteReader();
                resumedSession = reader.Read();
                sessionId = resumedSession ? Convert.ToInt32(reader["SESSION_ID"]) : 0;
            }

            if (!resumedSession)
            {
                using var sequenceCommand = connection.CreateCommand();
                sequenceCommand.Transaction = transaction;
                sequenceCommand.CommandText = "SELECT seq_quarterly_stock_count.NEXTVAL FROM dual";
                sessionId = Convert.ToInt32(sequenceCommand.ExecuteScalar());

                using var insertCommand = connection.CreateCommand();
                insertCommand.Transaction = transaction;
                insertCommand.BindByName = true;
                insertCommand.CommandText = @"
                    INSERT INTO quarterly_stock_count_sessions
                        (session_id, audit_quarter, branch_id, started_at, status)
                    VALUES
                        (:sessionId, TO_CHAR(SYSDATE, 'YYYY') || '-Q' || TO_CHAR(SYSDATE, 'Q'),
                         :branchId, SYSDATE, 'IN_PROGRESS')";
                insertCommand.Parameters.Add(new OracleParameter("sessionId", sessionId));
                insertCommand.Parameters.Add(new OracleParameter("branchId", branchId));
                insertCommand.ExecuteNonQuery();
            }

            transaction.Commit();
            _activeSessionId = sessionId;
            _activeBranchId = branchId;
            txtCountStatus.Text = resumedSession
                ? $"Resumed open stock-count session #{sessionId}."
                : $"Stock-count session #{sessionId} started.";
            cmbAuditBranch.IsEnabled = false;
            btnStartCount.IsEnabled = false;
            btnFinishCount.IsEnabled = true;
            btnSaveCount.IsEnabled = true;
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not start or resume the count session. Create the audit objects first. Details: " + ex.Message;
        }
    }

    private void BtnFinishCount_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionId == null) return;

        if (!string.IsNullOrWhiteSpace(txtCountedQuantity.Text))
        {
            var answer = MessageBox.Show(
                "There is an unsaved quantity in the form. Finish the session and discard that value?",
                "Unsaved Count", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        try
        {
            int affected = DatabaseHelper.ExecuteNonQuery(@"
                UPDATE quarterly_stock_count_sessions
                SET status = 'COMPLETED', completed_at = SYSDATE
                WHERE session_id = :sessionId AND status = 'IN_PROGRESS'",
                new OracleParameter("sessionId", _activeSessionId.Value));

            if (affected == 0)
            {
                txtCountStatus.Text = "This session was already completed or is no longer active.";
                ResetActiveSession();
                txtCountedQuantity.Clear();
                return;
            }

            txtCountStatus.Text = $"Stock-count session #{_activeSessionId} completed.";
            ResetActiveSession();
            txtCountedQuantity.Clear();
            LoadAuditRecords();
        }
        catch (Exception ex)
        {
            txtCountStatus.Text = "Could not complete the count session: " + ex.Message;
        }
    }

    private void ResetActiveSession()
    {
        _activeSessionId = null;
        _activeBranchId = null;
        cmbAuditBranch.IsEnabled = true;
        btnStartCount.IsEnabled = true;
        btnFinishCount.IsEnabled = false;
        btnSaveCount.IsEnabled = false;
    }

    private void BtnCreateAuditObjects_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureSequence("SEQ_QUARTERLY_STOCK_COUNT", "QUARTERLY_STOCK_COUNT_SESSIONS", "SESSION_ID");
            EnsureSequence("SEQ_QUARTERLY_STOCK_AUDIT", AuditTable, "AUDIT_ID");
            EnsureSequence("SEQ_HANDHELD_CACHE", CacheTable, "CACHE_ID");
            if (!ObjectExists("USER_TABLES", "QUARTERLY_STOCK_COUNT_SESSIONS"))
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    CREATE TABLE quarterly_stock_count_sessions (
                        session_id NUMBER PRIMARY KEY,
                        audit_quarter VARCHAR2(7) NOT NULL,
                        branch_id NUMBER NOT NULL REFERENCES branches(branch_id),
                        started_at DATE DEFAULT SYSDATE NOT NULL,
                        completed_at DATE,
                        status VARCHAR2(12) DEFAULT 'IN_PROGRESS' NOT NULL
                            CHECK (status IN ('IN_PROGRESS', 'COMPLETED'))
                    )");
            }
            if (!ObjectExists("USER_TABLES", AuditTable))
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    CREATE TABLE quarterly_stock_audit (
                        audit_id NUMBER PRIMARY KEY,
                        session_id NUMBER NOT NULL REFERENCES quarterly_stock_count_sessions(session_id),
                        audit_quarter VARCHAR2(7) NOT NULL,
                        branch_id NUMBER NOT NULL REFERENCES branches(branch_id),
                        product_id NUMBER NOT NULL REFERENCES products(product_id),
                        system_quantity NUMBER NOT NULL,
                        counted_quantity NUMBER NOT NULL CHECK (counted_quantity >= 0),
                        counted_at DATE DEFAULT SYSDATE NOT NULL,
                        CONSTRAINT uq_quarterly_stock_audit UNIQUE (session_id, product_id)
                    )");
            }
            else if (!ColumnExists(AuditTable, "SESSION_ID"))
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    ALTER TABLE quarterly_stock_audit
                    ADD (session_id NUMBER REFERENCES quarterly_stock_count_sessions(session_id))");
            }

            if (!ConstraintExists(AuditTable, "UQ_QUARTERLY_STOCK_AUDIT"))
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    ALTER TABLE quarterly_stock_audit
                    ADD CONSTRAINT uq_quarterly_stock_audit UNIQUE (session_id, product_id)");
            }

            if (!ObjectExists("USER_TABLES", CacheTable))
            {
                DatabaseHelper.ExecuteNonQuery(@"
                    CREATE TABLE handheld_terminal_cache (
                        cache_id NUMBER PRIMARY KEY,
                        branch_id NUMBER REFERENCES branches(branch_id),
                        product_id NUMBER REFERENCES products(product_id),
                        counted_quantity NUMBER,
                        captured_at DATE DEFAULT SYSDATE NOT NULL
                    )");
            }

            DatabaseHelper.ExecuteNonQuery(@"
                CREATE OR REPLACE VIEW quarterly_stock_audit_summary AS
                SELECT latest.audit_quarter,
                       latest.branch_id,
                       COUNT(latest.audit_id) AS items_counted,
                       SUM(latest.system_quantity) AS system_quantity_total,
                       SUM(latest.counted_quantity) AS counted_quantity_total,
                       SUM(latest.counted_quantity - latest.system_quantity) AS net_discrepancy,
                       SUM(ABS(latest.counted_quantity - latest.system_quantity)) AS total_variance,
                       SUM(CASE WHEN latest.counted_quantity <> latest.system_quantity THEN 1 ELSE 0 END) AS items_with_discrepancy
                FROM (
                    SELECT s.audit_quarter,
                           s.branch_id,
                           a.audit_id,
                           a.product_id,
                           a.system_quantity,
                           a.counted_quantity,
                           ROW_NUMBER() OVER (
                               PARTITION BY s.audit_quarter, s.branch_id, a.product_id
                               ORDER BY s.completed_at DESC, a.counted_at DESC, a.audit_id DESC
                           ) AS row_num
                    FROM quarterly_stock_count_sessions s
                    JOIN quarterly_stock_audit a ON a.session_id = s.session_id
                    WHERE s.status = 'COMPLETED'
                ) latest
                WHERE latest.row_num = 1
                GROUP BY latest.audit_quarter, latest.branch_id");

            txtAdminStatus.Text = "Audit table, summary view, and handheld cache table are ready.";
            LoadAuditRecords();
            LoadAuditObjects();
        }
        catch (Exception ex)
        {
            txtAdminStatus.Text = "Could not create audit objects: " + ex.Message;
        }
    }

    private static void EnsureSequence(string sequenceName, string tableName, string idColumn)
    {
        if (!Regex.IsMatch(sequenceName, @"^[A-Z][A-Z0-9_]{0,29}$") ||
            !Regex.IsMatch(tableName, @"^[A-Z][A-Z0-9_]{0,29}$") ||
            !Regex.IsMatch(idColumn, @"^[A-Z][A-Z0-9_]{0,29}$"))
        {
            throw new ArgumentException("Sequence initialization requires fixed Oracle identifiers.");
        }

        DataTable result = DatabaseHelper.ExecuteQuery(
            "SELECT COUNT(*) AS object_count FROM user_sequences WHERE sequence_name = :name",
            new OracleParameter("name", sequenceName));
        if (Convert.ToInt32(result.Rows[0]["OBJECT_COUNT"]) > 0) return;

        long startWith = 1;
        if (ObjectExists("USER_TABLES", tableName))
        {
            DataTable maxId = DatabaseHelper.ExecuteQuery(
                $"SELECT NVL(MAX({idColumn}), 0) + 1 AS next_id FROM {tableName}");
            startWith = Convert.ToInt64(maxId.Rows[0]["NEXT_ID"]);
        }

        DatabaseHelper.ExecuteNonQuery(
            $"CREATE SEQUENCE {sequenceName} START WITH {startWith} INCREMENT BY 1");
    }

    private static bool ObjectExists(string dictionaryView, string objectName)
    {
        if (dictionaryView != "USER_TABLES")
            throw new ArgumentException("Unsupported Oracle dictionary view.", nameof(dictionaryView));

        DataTable result = DatabaseHelper.ExecuteQuery(
            $"SELECT COUNT(*) AS object_count FROM {dictionaryView} WHERE table_name = :name",
            new OracleParameter("name", objectName));
        return Convert.ToInt32(result.Rows[0]["OBJECT_COUNT"]) > 0;
    }

    private static bool ColumnExists(string tableName, string columnName)
    {
        DataTable result = DatabaseHelper.ExecuteQuery(@"
            SELECT COUNT(*) AS column_count FROM user_tab_columns
            WHERE table_name = :tableName AND column_name = :columnName",
            new OracleParameter("tableName", tableName),
            new OracleParameter("columnName", columnName));
        return Convert.ToInt32(result.Rows[0]["COLUMN_COUNT"]) > 0;
    }

    private static bool ConstraintExists(string tableName, string constraintName)
    {
        DataTable result = DatabaseHelper.ExecuteQuery(
            "SELECT COUNT(*) AS constraint_count FROM user_constraints WHERE table_name = :tableName AND constraint_name = :constraintName",
            new OracleParameter("tableName", tableName),
            new OracleParameter("constraintName", constraintName));
        return Convert.ToInt32(result.Rows[0]["CONSTRAINT_COUNT"]) > 0;
    }

    private void BtnAddColumn_Click(object sender, RoutedEventArgs e)
    {
        string columnName = txtColumnName.Text.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(columnName, @"^[A-Z][A-Z0-9_]{0,29}$"))
        {
            MessageBox.Show("Use a simple Oracle column name: letters, numbers, and underscores; start with a letter.",
                "Invalid Column Name", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (cmbColumnType.SelectedItem is not ComboBoxItem selectedType || selectedType.Content is not string type)
        {
            txtAdminStatus.Text = "Select a supported column type.";
            return;
        }

        try
        {
            DataTable exists = DatabaseHelper.ExecuteQuery(@"
                SELECT COUNT(*) AS column_count FROM user_tab_columns
                WHERE table_name = :tableName AND column_name = :columnName",
                new OracleParameter("tableName", AuditTable),
                new OracleParameter("columnName", columnName));
            if (Convert.ToInt32(exists.Rows[0]["COLUMN_COUNT"]) > 0)
            {
                txtAdminStatus.Text = $"Column {columnName} already exists.";
                return;
            }

            DatabaseHelper.ExecuteNonQuery(
                $"ALTER TABLE {AuditTable} ADD ({columnName} {type})");
            txtAdminStatus.Text = $"Column {columnName} ({type}) added to the audit table.";
            txtColumnName.Clear();
        }
        catch (Exception ex)
        {
            txtAdminStatus.Text = "Could not add column. Create the audit table first. Details: " + ex.Message;
        }
    }

    private void BtnClearCache_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            "This permanently removes every temporary handheld-terminal cache row. Continue?",
            "Clear Handheld Cache", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            DatabaseHelper.ExecuteNonQuery($"TRUNCATE TABLE {CacheTable}");
            txtAdminStatus.Text = "Handheld terminal cache cleared. The table remains available.";
        }
        catch (Exception ex)
        {
            txtAdminStatus.Text = "Could not clear the cache. Create the audit objects first. Details: " + ex.Message;
        }
    }

    private void LoadAuditObjects()
    {
        try
        {
            dgAuditObjects.ItemsSource = DatabaseHelper.ExecuteQuery(@"
                SELECT object_name, object_type
                FROM user_objects
                WHERE object_type IN ('TABLE', 'VIEW')
                  AND SUBSTR(object_name, 1, LENGTH('QUARTERLY_STOCK_AUDIT_')) = 'QUARTERLY_STOCK_AUDIT_'
                  AND object_name NOT IN ('QUARTERLY_STOCK_AUDIT', 'QUARTERLY_STOCK_AUDIT_SUMMARY')
                ORDER BY object_type, object_name").DefaultView;
        }
        catch (Exception ex)
        {
            txtAdminStatus.Text = "Could not load audit objects: " + ex.Message;
        }
    }

    private void BtnRefreshObjects_Click(object sender, RoutedEventArgs e) => LoadAuditObjects();

    private void BtnArchiveAndRemove_Click(object sender, RoutedEventArgs e)
    {
        if (dgAuditObjects.SelectedItem is not DataRowView row)
        {
            MessageBox.Show("Select an audit table or view first.", "No Object Selected",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string objectName = row["OBJECT_NAME"].ToString() ?? "";
        string objectType = row["OBJECT_TYPE"].ToString() ?? "";
        if (!Regex.IsMatch(objectName, @"^QUARTERLY_STOCK_AUDIT_[A-Z0-9_]{1,8}$") ||
            objectType is not ("TABLE" or "VIEW"))
        {
            txtAdminStatus.Text = "The selected object is outside the allowed audit-object set.";
            return;
        }

        if (objectName is "QUARTERLY_STOCK_AUDIT" or "QUARTERLY_STOCK_AUDIT_SUMMARY")
        {
            txtAdminStatus.Text = "The active audit table and summary view are protected. Select an obsolete audit object instead.";
            return;
        }

        string archiveName = "ARCH_" + objectName[..Math.Min(objectName.Length, 6)] +
                             (objectType == "TABLE" ? "T" : "V") + DateTime.Now.ToString("yyMMddHHmmss") +
                             Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var answer = MessageBox.Show(
            $"A data snapshot will be created as {archiveName}, then {objectType} {objectName} will be removed. Continue?",
            "Archive and Remove Audit Object", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        bool archiveCreated = false;
        try
        {
            DatabaseHelper.ExecuteNonQuery($"CREATE TABLE {archiveName} AS SELECT * FROM {objectName}");
            archiveCreated = true;
            DatabaseHelper.ExecuteNonQuery($"DROP {objectType} {objectName}");
            txtAdminStatus.Text = $"Archived {objectName} as {archiveName} and removed the original {objectType.ToLowerInvariant()}.";
            LoadAuditObjects();
            LoadAuditRecords();
        }
        catch (Exception ex)
        {
            txtAdminStatus.Text = archiveCreated
                ? $"Archive {archiveName} was created, but {objectType.ToLowerInvariant()} {objectName} could not be removed. The original is still available. Details: {ex.Message}"
                : $"Could not archive {objectName}; the original object was not removed. Details: {ex.Message}";
            LoadAuditObjects();
        }
    }
}
