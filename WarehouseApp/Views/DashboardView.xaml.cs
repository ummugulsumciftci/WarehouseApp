using System.Data;
using System.Windows;
using System.Windows.Controls;
using Oracle.ManagedDataAccess.Client;
using WarehouseApp.Data;

namespace WarehouseApp.Views;

/// <summary>
/// Functionality 13: manager dashboard and monthly stock / count reports.
/// SQL used: aggregate functions (COUNT, SUM, ROUND), GROUP BY, HAVING, scalar subqueries.
/// </summary>
public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
        // Loaded runs every time the tab is opened, so the numbers are always up to date
        Loaded += (_, _) => LoadAll();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => LoadAll();

    private void LoadAll()
    {
        LoadKpis();
        LoadStockByBranch();
        LoadMonthlyCounts();
        LoadMonthlyTransfers();
    }

    // ---------- KPI tiles: one row, every column is a scalar subquery ----------
    private void LoadKpis()
    {
        const string sql = @"
            SELECT (SELECT COUNT(*) FROM branches)                                   AS branch_count,
                   (SELECT COUNT(*) FROM products)                                   AS product_count,
                   (SELECT NVL(SUM(quantity), 0) FROM stock)                         AS total_units,
                   (SELECT NVL(SUM(s.quantity * NVL(p.unit_price, 0)), 0)
                      FROM stock s JOIN products p ON p.product_id = s.product_id)   AS stock_value,
                   (SELECT COUNT(*) FROM transfer_requests WHERE status = 'Pending') AS pending_transfers,
                   (SELECT COUNT(*) FROM shipments
                     WHERE status IN ('Prepared', 'In Transit'))                     AS open_shipments
            FROM dual";
        try
        {
            DataRow r = DatabaseHelper.ExecuteQuery(sql).Rows[0];
            kpiBranches.Text = r["BRANCH_COUNT"].ToString();
            kpiProducts.Text = r["PRODUCT_COUNT"].ToString();
            kpiUnits.Text = Convert.ToDecimal(r["TOTAL_UNITS"]).ToString("N0");
            kpiValue.Text = Convert.ToDecimal(r["STOCK_VALUE"]).ToString("N2");
            kpiPending.Text = r["PENDING_TRANSFERS"].ToString();
            kpiShipments.Text = r["OPEN_SHIPMENTS"].ToString();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load dashboard figures: " + ex.Message);
        }

        // Count accuracy = % of counted items where counted quantity = system quantity.
        // Separate query, because the audit tables may not exist yet.
        try
        {
            DataRow r = DatabaseHelper.ExecuteQuery(@"
                SELECT ROUND(100 * SUM(CASE WHEN a.counted_quantity = a.system_quantity THEN 1 ELSE 0 END)
                             / NULLIF(COUNT(*), 0), 1) AS accuracy
                FROM quarterly_stock_audit a
                JOIN quarterly_stock_count_sessions s ON s.session_id = a.session_id
                WHERE s.status = 'COMPLETED'").Rows[0];
            kpiAccuracy.Text = r["ACCURACY"] == DBNull.Value ? "-" : r["ACCURACY"] + " %";
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            kpiAccuracy.Text = "-";
        }
        catch (Exception ex)
        {
            kpiAccuracy.Text = "-";
            MessageBox.Show("Could not load count accuracy: " + ex.Message);
        }
    }

    // ---------- Stock by branch: GROUP BY branch ----------
    private void LoadStockByBranch()
    {
        // LEFT JOIN so that a branch with no stock still appears (with 0)
        const string sql = @"
            SELECT b.branch_name,
                   COUNT(s.product_id)                            AS product_types,
                   NVL(SUM(s.quantity), 0)                        AS total_units,
                   NVL(SUM(s.quantity * NVL(p.unit_price, 0)), 0) AS stock_value
            FROM branches b
            LEFT JOIN stock s    ON s.branch_id = b.branch_id
            LEFT JOIN products p ON p.product_id = s.product_id
            GROUP BY b.branch_name
            ORDER BY stock_value DESC";
        try
        {
            dgStockByBranch.ItemsSource = DatabaseHelper.ExecuteQuery(sql).DefaultView;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load stock by branch: " + ex.Message);
        }
    }

    // ---------- Monthly count report: GROUP BY month + branch, HAVING minimum items ----------
    private void LoadMonthlyCounts()
    {
        if (!int.TryParse(txtMinItems.Text.Trim(), out int minItems) || minItems < 0)
        {
            MessageBox.Show("Minimum counted items must be a whole number (0 or more).",
                "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        const string sql = @"
            SELECT TO_CHAR(s.completed_at, 'YYYY-MM')              AS report_month,
                   b.branch_name,
                   COUNT(DISTINCT s.session_id)                     AS sessions,
                   COUNT(a.audit_id)                                AS items_counted,
                   SUM(CASE WHEN a.counted_quantity <> a.system_quantity
                            THEN 1 ELSE 0 END)                      AS items_with_difference,
                   SUM(a.counted_quantity - a.system_quantity)      AS net_difference,
                   ROUND(100 * SUM(CASE WHEN a.counted_quantity = a.system_quantity THEN 1 ELSE 0 END)
                             / COUNT(a.audit_id), 1)                AS accuracy_pct
            FROM quarterly_stock_count_sessions s
            JOIN quarterly_stock_audit a ON a.session_id = s.session_id
            JOIN branches b              ON b.branch_id = s.branch_id
            WHERE s.status = 'COMPLETED'
            GROUP BY TO_CHAR(s.completed_at, 'YYYY-MM'), b.branch_name
            HAVING COUNT(a.audit_id) >= :minItems
            ORDER BY report_month DESC, b.branch_name";
        try
        {
            dgMonthlyCounts.ItemsSource = DatabaseHelper.ExecuteQuery(sql,
                new OracleParameter("minItems", minItems)).DefaultView;
            txtCountInfo.Text = "Completed count sessions grouped by the month they were finished.";
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            dgMonthlyCounts.ItemsSource = null;
            txtCountInfo.Text = "No audit data yet. Create the audit objects in the Stock Audit tab first.";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load the monthly count report: " + ex.Message);
        }
    }

    // ---------- Monthly stock movement report: GROUP BY month ----------
    private void LoadMonthlyTransfers()
    {
        const string sql = @"
            SELECT TO_CHAR(r.request_date, 'YYYY-MM')                            AS report_month,
                   COUNT(*)                                                       AS requests,
                   SUM(CASE WHEN r.status = 'Completed' THEN 1 ELSE 0 END)        AS completed,
                   SUM(CASE WHEN r.status = 'Rejected'  THEN 1 ELSE 0 END)        AS rejected,
                   SUM(CASE WHEN r.status = 'Pending'   THEN 1 ELSE 0 END)        AS pending,
                   SUM(CASE WHEN r.status = 'Completed' THEN r.quantity ELSE 0 END) AS units_moved,
                   SUM(CASE WHEN r.status = 'Completed'
                            THEN r.quantity * NVL(p.unit_price, 0) ELSE 0 END)    AS value_moved
            FROM transfer_requests r
            JOIN products p ON p.product_id = r.product_id
            GROUP BY TO_CHAR(r.request_date, 'YYYY-MM')
            ORDER BY report_month DESC";
        try
        {
            dgMonthlyTransfers.ItemsSource = DatabaseHelper.ExecuteQuery(sql).DefaultView;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load the monthly transfer report: " + ex.Message);
        }
    }
}
