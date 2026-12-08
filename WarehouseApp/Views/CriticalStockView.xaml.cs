using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Oracle.ManagedDataAccess.Client;
using WarehouseApp.Data;

namespace WarehouseApp.Views;

/// <summary>
/// Functionality 11: critical stock alerts – items whose quantity is below the product's minimum level.
/// SQL used: SELECT, JOIN, WHERE, correlated subqueries.
/// </summary>
public partial class CriticalStockView : UserControl
{
    public CriticalStockView()
    {
        InitializeComponent();
        Loaded += (_, _) => { LoadBranches(); LoadAlerts(); };
    }

    private void LoadBranches()
    {
        try
        {
            DataTable dt = DatabaseHelper.ExecuteQuery(
                "SELECT branch_id, branch_name FROM branches ORDER BY branch_name");
            DataRow all = dt.NewRow();
            all["BRANCH_ID"] = 0;
            all["BRANCH_NAME"] = "All Branches";
            dt.Rows.InsertAt(all, 0);

            cmbBranch.ItemsSource = dt.DefaultView;
            cmbBranch.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load branches: " + ex.Message);
        }
    }

    private void LoadAlerts()
    {
        // For every critical item, the subqueries suggest the other branch
        // that holds the most of the same product (a good transfer source).
        const string sql = @"
            SELECT b.branch_name, p.product_name, p.category,
                   s.quantity, p.min_stock_level,
                   p.min_stock_level - s.quantity AS shortage,
                   (SELECT b2.branch_name
                    FROM stock s2
                    JOIN branches b2 ON b2.branch_id = s2.branch_id
                    WHERE s2.product_id = s.product_id
                      AND s2.branch_id <> s.branch_id
                      AND s2.quantity > 0
                    ORDER BY s2.quantity DESC
                    FETCH FIRST 1 ROWS ONLY) AS suggested_source,
                   (SELECT MAX(s3.quantity)
                    FROM stock s3
                    WHERE s3.product_id = s.product_id
                      AND s3.branch_id <> s.branch_id) AS source_quantity
            FROM stock s
            JOIN products p ON p.product_id = s.product_id
            JOIN branches b ON b.branch_id = s.branch_id
            WHERE s.quantity < p.min_stock_level
              AND (:branchId = 0 OR s.branch_id = :branchId)
            ORDER BY shortage DESC, b.branch_name";

        int branchId = cmbBranch.SelectedValue == null ? 0 : Convert.ToInt32(cmbBranch.SelectedValue);
        try
        {
            DataTable dt = DatabaseHelper.ExecuteQuery(sql, new OracleParameter("branchId", branchId));
            dgCritical.ItemsSource = dt.DefaultView;

            if (dt.Rows.Count == 0)
            {
                txtSummary.Text = "All stock levels are above their minimum. No action needed.";
                bannerAlert.Background = new SolidColorBrush(Color.FromRgb(0xDF, 0xF0, 0xD8));
            }
            else
            {
                txtSummary.Text = $"⚠ {dt.Rows.Count} item(s) are below the minimum stock level. " +
                                  "Create a transfer request from the suggested source branch.";
                bannerAlert.Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xD7, 0xDA));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load critical stock: " + ex.Message);
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => LoadAlerts();
}