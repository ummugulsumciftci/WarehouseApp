using System.Data;
using System.Windows;
using System.Windows.Controls;
using Oracle.ManagedDataAccess.Client;
using WarehouseApp.Data;

namespace WarehouseApp.Views;

/// <summary>
/// Functionality 12: branch-based discrepancy and shrinkage (loss) analysis.
/// Compares the system quantity with the physically counted quantity
/// stored by the Stock Audit module (functionality 6).
/// SQL used: SELECT, JOIN, GROUP BY, HAVING, correlated subquery.
/// </summary>
public partial class ShrinkageAnalysisView : UserControl
{
    // Shared FROM/WHERE part of both queries.
    // The subquery keeps only the LATEST completed count session of each branch in each quarter,
    // so a branch that was counted twice in the same quarter is not counted double.
    private const string CountedItemsSource = @"
        FROM quarterly_stock_audit a
        JOIN quarterly_stock_count_sessions s ON s.session_id = a.session_id
        JOIN branches b ON b.branch_id = a.branch_id
        JOIN products p ON p.product_id = a.product_id
        WHERE s.status = 'COMPLETED'
          AND (:quarter = 'ALL' OR s.audit_quarter = :quarter)
          AND s.session_id = (
                SELECT MAX(s2.session_id)
                FROM quarterly_stock_count_sessions s2
                WHERE s2.branch_id = s.branch_id
                  AND s2.audit_quarter = s.audit_quarter
                  AND s2.status = 'COMPLETED')";

    public ShrinkageAnalysisView()
    {
        InitializeComponent();
        // Loaded runs every time the tab is opened, so the data is always fresh
        Loaded += (_, _) =>
        {
            LoadQuarters();
            LoadBranchAnalysis();
        };
    }

    private void LoadQuarters()
    {
        object? previous = cmbQuarter.SelectedValue;
        try
        {
            DataTable dt = DatabaseHelper.ExecuteQuery(@"
                SELECT DISTINCT audit_quarter AS quarter_value, audit_quarter AS quarter_label
                FROM quarterly_stock_count_sessions
                WHERE status = 'COMPLETED'
                ORDER BY audit_quarter DESC");

            // Extra first row "All quarters" (only in memory, like "All Branches" in Stock Search)
            DataRow all = dt.NewRow();
            all["QUARTER_VALUE"] = "ALL";
            all["QUARTER_LABEL"] = "All quarters";
            dt.Rows.InsertAt(all, 0);

            cmbQuarter.ItemsSource = dt.DefaultView;
            cmbQuarter.SelectedValue = previous ?? "ALL";
            if (cmbQuarter.SelectedIndex < 0) cmbQuarter.SelectedIndex = 0;
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            // ORA-00942: table does not exist -> audit tables were not created yet
            cmbQuarter.ItemsSource = null;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load quarters: " + ex.Message);
        }
    }

    private string SelectedQuarter => cmbQuarter.SelectedValue?.ToString() ?? "ALL";

    private void BtnAnalyze_Click(object sender, RoutedEventArgs e) => LoadBranchAnalysis();

    // Branch summary: GROUP BY branch, HAVING filters by the minimum missing units
    private void LoadBranchAnalysis()
    {
        if (!int.TryParse(txtMinMissing.Text.Trim(), out int minMissing) || minMissing < 0)
        {
            MessageBox.Show("Minimum missing units must be a whole number (0 or more).",
                "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string sql = @"
            SELECT b.branch_id,
                   b.branch_name,
                   COUNT(*)                                  AS items_counted,
                   SUM(a.system_quantity)                    AS system_total,
                   SUM(a.counted_quantity)                   AS counted_total,
                   SUM(a.counted_quantity - a.system_quantity) AS net_difference,
                   SUM(CASE WHEN a.counted_quantity < a.system_quantity
                            THEN a.system_quantity - a.counted_quantity ELSE 0 END) AS missing_units,
                   SUM(CASE WHEN a.counted_quantity > a.system_quantity
                            THEN a.counted_quantity - a.system_quantity ELSE 0 END) AS surplus_units,
                   SUM(CASE WHEN a.counted_quantity < a.system_quantity
                            THEN (a.system_quantity - a.counted_quantity) * NVL(p.unit_price, 0)
                            ELSE 0 END)                       AS shrinkage_value,
                   ROUND(100 * SUM(CASE WHEN a.counted_quantity < a.system_quantity
                                        THEN a.system_quantity - a.counted_quantity ELSE 0 END)
                             / NULLIF(SUM(a.system_quantity), 0), 2) AS shrinkage_rate
            " + CountedItemsSource + @"
            GROUP BY b.branch_id, b.branch_name
            HAVING SUM(CASE WHEN a.counted_quantity < a.system_quantity
                            THEN a.system_quantity - a.counted_quantity ELSE 0 END) >= :minMissing
            ORDER BY shrinkage_value DESC, b.branch_name";

        try
        {
            dgBranches.ItemsSource = DatabaseHelper.ExecuteQuery(sql,
                new OracleParameter("quarter", SelectedQuarter),
                new OracleParameter("minMissing", minMissing)).DefaultView;
            dgProducts.ItemsSource = null;
            txtDetailTitle.Text = "Products with a difference (select a branch above)";
        }
        catch (OracleException ex) when (ex.Number == 942)
        {
            dgBranches.ItemsSource = null;
            txtDetailTitle.Text = "No audit data yet. Create the audit objects and finish a count session in the Stock Audit tab.";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load the shrinkage analysis: " + ex.Message);
        }
    }

    // Product details of the selected branch: only products where counted <> system
    private void DgBranches_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (dgBranches.SelectedItem is not DataRowView row) return;

        int branchId = Convert.ToInt32(row["BRANCH_ID"]);
        string sql = @"
            SELECT s.audit_quarter,
                   p.product_name,
                   p.category,
                   a.system_quantity,
                   a.counted_quantity,
                   a.counted_quantity - a.system_quantity AS difference,
                   CASE WHEN a.counted_quantity < a.system_quantity
                        THEN (a.system_quantity - a.counted_quantity) * NVL(p.unit_price, 0)
                        ELSE 0 END AS loss_value
            " + CountedItemsSource + @"
              AND a.branch_id = :branchId
              AND a.counted_quantity <> a.system_quantity
            ORDER BY loss_value DESC, p.product_name";

        try
        {
            dgProducts.ItemsSource = DatabaseHelper.ExecuteQuery(sql,
                new OracleParameter("quarter", SelectedQuarter),
                new OracleParameter("branchId", branchId)).DefaultView;
            txtDetailTitle.Text = $"Products with a difference – {row["BRANCH_NAME"]}";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load product details: " + ex.Message);
        }
    }
}
