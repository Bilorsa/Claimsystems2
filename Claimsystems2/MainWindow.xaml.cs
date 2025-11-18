using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Claimsystem2
{

    public partial class MainWindow : Window
    {
        // FILE / STORAGE
        private const long MAX_FILE_BYTES = 5 * 1024 * 1024; // 5 MB
        private readonly string[] ALLOWED_EXTENSIONS = new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx" };

        private readonly string appDataFolder;
        private readonly string filesFolder;
        private readonly string dataFilePath;
        private readonly string usersFilePath;

        public ObservableCollection<Claim> Claims { get; set; } = new ObservableCollection<Claim>();

        
        private List<AppUser> Users = new List<AppUser>();
        private AppUser CurrentUser = null;

        // Uploaded file temp
        private string uploadedFileFullPath = string.Empty;
        private string uploadedFileOriginalName = string.Empty;

        // Configuration / rules (could be externalized)
        private readonly double MAX_HOURS_PER_CLAIM = 12.0;
        private readonly double MAX_HOURS_PER_MONTH = 160.0;
        private readonly double DEFAULT_MIN_RATE = 50.0;
        private readonly double DEFAULT_MAX_RATE = 1000.0;
        private readonly double AUTO_APPROVE_THRESHOLD = 1000.00; // totals <= this auto-approved
        private readonly string[] autoRejectReasons = new[] { "EXCEEDS_HOURS_PER_CLAIM", "RATE_OUT_OF_RANGE", "DUPLICATE_RECENT" };

        // Example per-lecturer rate overrides (could come from DB)
        private Dictionary<string, (double min, double max)> LecturerRateRules = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase)
        {
            // e.g. {"Dr Smith", (75, 200)}
        };

        public MainWindow()
        {
            InitializeComponent();
            DataContext = this;
            dgClaims.ItemsSource = Claims;

            appDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaimSystem");
            filesFolder = Path.Combine(appDataFolder, "Files");
            dataFilePath = Path.Combine(appDataFolder, "claims.json");
            usersFilePath = Path.Combine(appDataFolder, "users.json");

            Directory.CreateDirectory(filesFolder);

            LoadUsers();
            LoadClaimsFromDisk();
            UpdateRulesText();
            UpdateUIForLoginState();
        }

        #region Login / Users
        private void LoadUsers()
        {
            try
            {
                if (File.Exists(usersFilePath))
                {
                    var json = File.ReadAllText(usersFilePath);
                    var list = JsonSerializer.Deserialize<List<AppUser>>(json);
                    if (list != null) Users = list;
                }
                else
                {
                    // Seed demo users
                    Users = new List<AppUser>
                    {
                        new AppUser { Username="lecturer1", Password="pass", Role=UserRole.Lecturer },
                        new AppUser { Username="approver1", Password="pass", Role=UserRole.Approver },
                        new AppUser { Username="manager1", Password="pass", Role=UserRole.Manager },
                        new AppUser { Username="admin", Password="admin", Role=UserRole.Admin }
                    };
                    SaveUsers();
                }
            }
            catch
            {
                // ignore
            }
        }

        private void SaveUsers()
        {
            try
            {
                var j = JsonSerializer.Serialize(Users, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(usersFilePath, j);
            }
            catch { }
        }

        private void BtnLogin_Click(object sender, RoutedEventArgs e)
        {
            txtLoginMessage.Text = "";
            var username = txtUsername.Text?.Trim();
            var password = txtPassword.Password ?? "";

            var user = Users.FirstOrDefault(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase) && u.Password == password);
            if (user == null)
            {
                txtLoginMessage.Text = "Invalid username or password";
                return;
            }

            CurrentUser = user;
            txtCurrentUser.Text = $"{CurrentUser.Username} ({CurrentUser.Role})";
            txtUsername.Clear();
            txtPassword.Clear();
            btnLogout.Visibility = Visibility.Visible;
            UpdateUIForLoginState();
        }

        private void BtnLogout_Click(object sender, RoutedEventArgs e)
        {
            CurrentUser = null;
            txtCurrentUser.Text = "";
            btnLogout.Visibility = Visibility.Collapsed;
            UpdateUIForLoginState();
        }

        private void UpdateUIForLoginState()
        {
            bool loggedIn = CurrentUser != null;
            // Submission allowed only to Lecturers (or Admin)
            bool allowSubmit = loggedIn && (CurrentUser.Role == UserRole.Lecturer || CurrentUser.Role == UserRole.Admin);
            txtLecturerName.IsEnabled = allowSubmit;
            txtHoursWorked.IsEnabled = allowSubmit;
            txtHourlyRate.IsEnabled = allowSubmit;
            txtNotes.IsEnabled = allowSubmit;

            // Approve/Reject buttons enabled only for Approver/Manager/Admin
            foreach (var row in FindVisualChildren<System.Windows.Controls.Button>(dgClaims))
            {
                if (row.Content?.ToString() == "Approve" || row.Content?.ToString() == "Reject")
                {
                    row.IsEnabled = loggedIn && (CurrentUser.Role == UserRole.Approver || CurrentUser.Role == UserRole.Manager || CurrentUser.Role == UserRole.Admin);
                }
            }
        }
        #endregion

        #region File Upload/Open
        private void UploadFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Documents (.pdf;.doc;.docx;.xls;.xlsx)|.pdf;.doc;.docx;.xls;.xlsx|All files|.",
                Title = "Select Supporting Document"
            };

            if (dlg.ShowDialog() == true)
            {
                var fi = new FileInfo(dlg.FileName);

                if (!ALLOWED_EXTENSIONS.Contains(fi.Extension.ToLower()))
                {
                    MessageBox.Show("Only PDF, DOC, DOCX, XLS and XLSX formats are allowed.", "Invalid File Type", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (fi.Length > MAX_FILE_BYTES)
                {
                    MessageBox.Show($"File too large. Maximum allowed size is {MAX_FILE_BYTES / (1024 * 1024)} MB.", "File Too Large", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                uploadedFileFullPath = dlg.FileName;
                uploadedFileOriginalName = fi.Name;
                txtFilePath.Text = fi.Name;
            }
        }

        private void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn)
            {
                var storedPath = btn.Tag as string;
                if (!string.IsNullOrWhiteSpace(storedPath) && File.Exists(storedPath))
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(storedPath) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Unable to open file: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                else
                {
                    MessageBox.Show("File not found.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        }
        #endregion

        #region Submit Claim + Automated Verification
        private void SubmitClaim_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentUser == null || !(CurrentUser.Role == UserRole.Lecturer || CurrentUser.Role == UserRole.Admin))
            {
                MessageBox.Show("You must be logged in as a Lecturer (or Admin) to submit claims.", "Authentication Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Basic validation
            if (string.IsNullOrWhiteSpace(txtLecturerName.Text) ||
                string.IsNullOrWhiteSpace(txtHoursWorked.Text) ||
                string.IsNullOrWhiteSpace(txtHourlyRate.Text))
            {
                MessageBox.Show("Please fill in all required fields.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!double.TryParse(txtHoursWorked.Text, out double hours) ||
                !double.TryParse(txtHourlyRate.Text, out double rate))
            {
                MessageBox.Show("Please enter valid numeric values for hours and rate.", "Input Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // handle uploaded file copy
            string storedFilePath = null;
            string origFileName = null;
            if (!string.IsNullOrEmpty(uploadedFileFullPath) && File.Exists(uploadedFileFullPath))
            {
                origFileName = uploadedFileOriginalName;
                var newFileName = Guid.NewGuid().ToString() + Path.GetExtension(uploadedFileFullPath);
                storedFilePath = Path.Combine(filesFolder, newFileName);
                File.Copy(uploadedFileFullPath, storedFilePath, overwrite: true);
            }

            var newClaim = new Claim
            {
                Id = Guid.NewGuid().ToString(),
                LecturerName = txtLecturerName.Text.Trim(),
                HoursWorked = Math.Round(hours, 2),
                HourlyRate = Math.Round(rate, 2),
                Notes = txtNotes.Text.Trim(),
                Status = "Pending",
                DateSubmitted = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                StoredFilePath = storedFilePath,
                OriginalFileName = origFileName,
                History = new List<string>()
            };
            newClaim.TotalAmount = Math.Round(newClaim.HoursWorked * newClaim.HourlyRate, 2);

            // Run automated verification
            RunAutomatedVerification(newClaim);

            // Add claim and persist
            Claims.Add(newClaim);
            SaveClaimsToDisk();

            MessageBox.Show($"Claim submitted. Status: {newClaim.Status}", "Submitted", MessageBoxButton.OK, MessageBoxImage.Information);

            // Reset form
            txtLecturerName.Clear();
            txtHoursWorked.Clear();
            txtHourlyRate.Clear();
            txtNotes.Clear();
            txtFilePath.Text = "No file selected";
            uploadedFileFullPath = string.Empty;
            uploadedFileOriginalName = string.Empty;

            dgClaims.Items.Refresh();
        }

        private void RunAutomatedVerification(Claim claim)
        {
            // 1) Hours per claim
            if (claim.HoursWorked > MAX_HOURS_PER_CLAIM)
            {
                claim.Status = "Auto-Rejected";
                claim.AddHistory($"Auto-Rejected: exceeds max hours per claim ({claim.HoursWorked} > {MAX_HOURS_PER_CLAIM}).");
                return;
            }

            // 2) Hours per month (sum of existing approved/pending for same lecturer this month)
            var now = DateTime.Now;
            var monthStart = new DateTime(now.Year, now.Month, 1);
            double existingHoursThisMonth = Claims
                .Where(c => c.LecturerName.Equals(claim.LecturerName, StringComparison.OrdinalIgnoreCase))
                .Where(c =>
                {
                    if (DateTime.TryParse(c.DateSubmitted, out DateTime dt)) return dt >= monthStart;
                    return false;
                })
                .Sum(c => c.HoursWorked);

            if (existingHoursThisMonth + claim.HoursWorked > MAX_HOURS_PER_MONTH)
            {
                claim.Status = "RequiresManagerApproval";
                claim.AddHistory($"RequiresManagerApproval: monthly hours would exceed {MAX_HOURS_PER_MONTH} (existing {existingHoursThisMonth} + {claim.HoursWorked}).");
                return;
            }

            // 3) Hourly rate range rules (per lecturer override or default)
            if (LecturerRateRules.TryGetValue(claim.LecturerName, out var rule))
            {
                if (claim.HourlyRate < rule.min || claim.HourlyRate > rule.max)
                {
                    claim.Status = "Auto-Rejected";
                    claim.AddHistory($"Auto-Rejected: hourly rate {claim.HourlyRate} not within allowed range [{rule.min},{rule.max}] for {claim.LecturerName}.");
                    return;
                }
            }
            else
            {
                if (claim.HourlyRate < DEFAULT_MIN_RATE || claim.HourlyRate > DEFAULT_MAX_RATE)
                {
                    claim.Status = "Auto-Rejected";
                    claim.AddHistory($"Auto-Rejected: hourly rate {claim.HourlyRate} outside default range [{DEFAULT_MIN_RATE},{DEFAULT_MAX_RATE}].");
                    return;
                }
            }

            // 4) Duplicate detection (same lecturer, same amount, within last 7 days)
            var sevenDaysAgo = DateTime.Now.AddDays(-7);
            bool duplicate = Claims.Any(c =>
                c.LecturerName.Equals(claim.LecturerName, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs(c.TotalAmount - claim.TotalAmount) < 0.01 &&
                DateTime.TryParse(c.DateSubmitted, out DateTime dt) && dt >= sevenDaysAgo);
            if (duplicate)
            {
                claim.Status = "RequiresManagerApproval";
                claim.AddHistory("RequiresManagerApproval: possible duplicate claim detected in last 7 days.");
                return;
            }

            // 5) Auto-approve low-value claims
            if (claim.TotalAmount <= AUTO_APPROVE_THRESHOLD)
            {
                claim.Status = "Auto-Approved";
                claim.AddHistory($"Auto-Approved: total {claim.TotalAmount} <= {AUTO_APPROVE_THRESHOLD}.");
                return;
            }

            // Default: Requires Manager Approval
            claim.Status = "RequiresManagerApproval";
            claim.AddHistory("RequiresManagerApproval: default route for manual review.");
        }
        #endregion

        #region Approve / Reject Rows
        private void ApproveRow_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentUser == null || !(CurrentUser.Role == UserRole.Approver || CurrentUser.Role == UserRole.Manager || CurrentUser.Role == UserRole.Admin))
            {
                MessageBox.Show("You must be logged in as an Approver/Manager/Admin to approve claims.", "Permission Denied", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (sender is System.Windows.Controls.Button btn && btn.Tag is Claim claim)
            {
                claim.Status = "Approved";
                claim.AddHistory($"Approved by {CurrentUser.Username} ({CurrentUser.Role}) on {DateTime.Now:yyyy-MM-dd HH:mm}");
                SaveClaimsToDisk();
                dgClaims.Items.Refresh();
                MessageBox.Show($"Claim for {claim.LecturerName} approved.", "Approved", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void RejectRow_Click(object sender, RoutedEventArgs e)
        {
            if (CurrentUser == null || !(CurrentUser.Role == UserRole.Approver || CurrentUser.Role == UserRole.Manager || CurrentUser.Role == UserRole.Admin))
            {
                MessageBox.Show("You must be logged in as an Approver/Manager/Admin to reject claims.", "Permission Denied", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (sender is System.Windows.Controls.Button btn && btn.Tag is Claim claim)
            {
                claim.Status = "Rejected";
                claim.AddHistory($"Rejected by {CurrentUser.Username} ({CurrentUser.Role}) on {DateTime.Now:yyyy-MM-dd HH:mm}");
                SaveClaimsToDisk();
                dgClaims.Items.Refresh();
                MessageBox.Show($"Claim for {claim.LecturerName} rejected.", "Rejected", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        #endregion

        #region History View
        private void ViewHistory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.Tag is Claim claim)
            {
                var hist = string.Join(Environment.NewLine, claim.History ?? new List<string> { "No history." });
                MessageBox.Show(hist, $"History for {claim.LecturerName}", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        #endregion

        #region Persistence
        private void SaveClaimsToDisk()
        {
            try
            {
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(Claims, options);
                File.WriteAllText(dataFilePath, json);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to save claims: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadClaimsFromDisk()
        {
            try
            {
                if (File.Exists(dataFilePath))
                {
                    var json = File.ReadAllText(dataFilePath);
                    var items = JsonSerializer.Deserialize<ObservableCollection<Claim>>(json);
                    if (items != null)
                    {
                        foreach (var c in items) Claims.Add(c);
                    }
                }
            }
            catch
            {
                // Ignored - if load fails don't crash the app
            }
        }
        #endregion

        #region Helpers / UI
        private void UpdateRulesText()
        {
            txtRules.Text =
                $"Max hours/claim: {MAX_HOURS_PER_CLAIM}\n" +
                $"Max hours/month: {MAX_HOURS_PER_MONTH}\n" +
                $"Rate range default: {DEFAULT_MIN_RATE} - {DEFAULT_MAX_RATE}\n" +
                $"Auto-approve <= {AUTO_APPROVE_THRESHOLD}\n" +
                $"Roles: Lecturer (submit), Approver/Manager (approve/reject)";
        }

        // Utility to find buttons in DataGrid rows for enabling/disabling
        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject depObj) where T : DependencyObject
        {
            if (depObj == null) yield break;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(depObj); i++)
            {
                var child = VisualTreeHelper.GetChild(depObj, i);
                if (child is T t) yield return t;
                foreach (var childOfChild in FindVisualChildren<T>(child))
                    yield return childOfChild;
            }
        }
        #endregion
    }

    // Simple App user model
    public class AppUser
    {
        public string Username { get; set; }
        // NOTE: Plain text password for demo only. Replace by hash/salt in production.
        public string Password { get; set; }
        public UserRole Role { get; set; }
    }

    public enum UserRole
    {
        Lecturer,
        Approver,
        Manager,
        Admin
    }

    // Claim model implementing INotifyPropertyChanged so UI updates on property changes
    public class Claim : INotifyPropertyChanged
    {
        public string Id { get; set; }

        private string lecturerName;
        public string LecturerName { get => lecturerName; set { lecturerName = value; OnPropertyChanged(nameof(LecturerName)); } }

        private double hoursWorked;
        public double HoursWorked { get => hoursWorked; set { hoursWorked = value; OnPropertyChanged(nameof(HoursWorked)); } }

        private double hourlyRate;
        public double HourlyRate { get => hourlyRate; set { hourlyRate = value; OnPropertyChanged(nameof(HourlyRate)); } }

        private double totalAmount;
        public double TotalAmount { get => totalAmount; set { totalAmount = value; OnPropertyChanged(nameof(TotalAmount)); } }

        private string notes;
        public string Notes { get => notes; set { notes = value; OnPropertyChanged(nameof(Notes)); } }

        private string status;
        public string Status { get => status; set { status = value; OnPropertyChanged(nameof(Status)); } }

        public string DateSubmitted { get; set; }

        // File properties
        public string StoredFilePath { get; set; } // full path inside app folder
        public string OriginalFileName { get; set; }

        public bool HasFile => !string.IsNullOrEmpty(StoredFilePath) && File.Exists(StoredFilePath);

        public List<string> History { get; set; } = new List<string>();

        public void AddHistory(string entry)
        {
            History ??= new List<string>();
            History.Insert(0, $"{DateTime.Now:yyyy-MM-dd HH:mm} - {entry}");
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void OnPropertyChanged(string prop) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}