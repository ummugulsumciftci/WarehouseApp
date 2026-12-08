using System.Data;
using System.Windows;
using System.Windows.Controls;
using Oracle.ManagedDataAccess.Client;
using WarehouseApp.Data;

namespace WarehouseApp.Views;

/// <summary>
/// Functionality 14 (viewing part): every stock change written by trigger TRG_STOCK_AUDIT.
/// SQL used: SELECT, LEFT JOIN, WHERE, LIKE.
/// </summary>
public partial class StockHistoryView : UserControl
{
    public StockHistoryView()
    {
        InitializeComponent();
        Loaded += (_, _) => { LoadFilters(); LoadLog(); };
    }

    private static DataView WithAllOption(DataTable dt, string idCol, string nameCol, string allText)
    {
        DataRow all = dt.NewRow();
        all[idCol] = 0;
        all[nameCol] = allText;
        dt.Rows.InsertAt(all, 0);
        return dt.DefaultView;
    }

    private void LoadFilters()
    {
        try
        {
            cmbBranch.ItemsSource = WithAllOption(DatabaseHelper.ExecuteQuery(
                "SELECT branch_id, branch_name FROM branches ORDER BY branch_name"),
                "BRANCH_ID", "BRANCH_NAME", "All Branches");
            cmbBranch.SelectedIndex = 0;

            cmbProduct.ItemsSource = WithAllOption(DatabaseHelper.ExecuteQuery(
                "SELECT product_id, product_name FROM products ORDER BY product_name"),
                "PRODUCT_ID", "PRODUCT_NAME", "All Products");
            cmbProduct.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load filters: " + ex.Message);
        }
    }

    private void LoadLog()
    {
        // LEFT JOIN: the log is kept even if a branch or product is deleted later
        const string sql = @"
            SELECT l.log_id, l.changed_at, l.changed_by, l.action,
                   NVL(b.branch_name, 'Branch #' || l.branch_id)    AS branch_name,
                   NVL(p.product_name, 'Product #' || l.product_id) AS product_name,
                   l.old_quantity, l.new_quantity,
                   NVL(l.new_quantity, 0) - NVL(l.old_quantity, 0)  AS qty_change
            FROM stock_audit_log l
            LEFT JOIN branches b ON b.branch_id = l.branch_id
            LEFT JOIN products p ON p.product_id = l.product_id
            WHERE (:branchId = 0 OR l.branch_id = :branchId)
              AND (:productId = 0 OR l.product_id = :productId)
              AND UPPER(l.changed_by) LIKE UPPER(:userName)
            ORDER BY l.log_id DESC";

        int branchId = cmbBranch.SelectedValue == null ? 0 : Convert.ToInt32(cmbBranch.SelectedValue);
        int productId = cmbProduct.SelectedValue == null ? 0 : Convert.ToInt32(cmbProduct.SelectedValue);
        try
        {
            dgLog.ItemsSource = DatabaseHelper.ExecuteQuery(sql,
                new OracleParameter("branchId", branchId),
                new OracleParameter("productId", productId),
                new OracleParameter("userName", "%" + txtUser.Text.Trim() + "%")).DefaultView;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not load the audit trail: " + ex.Message);
        }
    }

    private void BtnSearch_Click(object sender, RoutedEventArgs e) => LoadLog();
}