using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using RevitBatchLocalOpen;
using Forms = System.Windows.Forms;

namespace RevitDetachModels
{
    public partial class SetupWindow : Window
    {
        private readonly ObservableCollection<ModelRow> rows = new ObservableCollection<ModelRow>();
        private readonly HashSet<string> sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly string version;
        private readonly string username;
        private bool isLoading;

        internal SetupWindow(string version, string username)
        {
            InitializeComponent();
            this.version = version;
            this.username = username;
            ModelsGrid.ItemsSource = rows;
        }

        internal List<CopyJob> Jobs { get; private set; }
        internal bool KeepWorksets => PreserveWorksets.IsChecked == true;

        protected override void OnClosed(EventArgs e)
        {
            cancellation.Cancel();
            if (!isLoading)
                cancellation.Dispose();
            base.OnClosed(e);
        }

        private async void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            if (isLoading)
                return;
            var dialog = new OpenFileDialog
            {
                Filter = "Модели Revit (*.rvt)|*.rvt",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) == true)
                await AddAsync(dialog.FileNames);
        }

        private async void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            if (isLoading)
                return;
            string path = PickFolder("Выберите папку с исходными моделями", "");
            if (path != null)
                await AddAsync(new[] { path });
        }

        private async void AddPaths_Click(object sender, RoutedEventArgs e)
        {
            if (isLoading)
                return;
            string[] paths = ModelSources.ReadLines(SourcePaths.Text);
            if (paths.Length != 0 && await AddAsync(paths))
                SourcePaths.Clear();
        }

        private async Task<bool> AddAsync(string[] paths)
        {
            isLoading = true;
            StartButton.IsEnabled = false;
            StatusText.Text = "Получение списка моделей…";
            CancellationToken token = cancellation.Token;
            try
            {
                SourceList result = await Task.Run(() => ModelSources.ResolveAsync(paths, version, username, token), token);
                if (token.IsCancellationRequested)
                    return false;
                foreach (string model in result.Models.Where(sources.Add))
                    rows.Add(new ModelRow(model));
                StatusText.Text = "Моделей в списке: " + rows.Count;
                if (result.Issues.Count != 0)
                    MessageBox.Show(this, string.Join(Environment.NewLine, result.Issues),
                        "Часть путей не удалось добавить", MessageBoxButton.OK, MessageBoxImage.Warning);
                return result.Issues.Count == 0;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                isLoading = false;
                if (token.IsCancellationRequested)
                    cancellation.Dispose();
                else
                    StartButton.IsEnabled = true;
            }
        }

        private void ChooseOutput_Click(object sender, RoutedEventArgs e)
        {
            string path = PickFolder("Выберите папку назначения", OutputFolder.Text);
            if (path != null)
                OutputFolder.Text = path;
        }

        private string PickFolder(string description, string initialPath)
        {
            using (var dialog = new Forms.FolderBrowserDialog { Description = description, SelectedPath = initialPath })
            {
                var owner = new DialogOwner(new WindowInteropHelper(this).Handle);
                return dialog.ShowDialog(owner) == Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        private sealed class DialogOwner : Forms.IWin32Window
        {
            public DialogOwner(IntPtr handle) => Handle = handle;

            public IntPtr Handle { get; }
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e) => SetIncluded(true);
        private void SelectNone_Click(object sender, RoutedEventArgs e) => SetIncluded(false);

        private void SetIncluded(bool included)
        {
            CommitEdits();
            foreach (ModelRow row in rows)
                row.Included = included;
            ModelsGrid.Items.Refresh();
        }

        private void Start_Click(object sender, RoutedEventArgs e)
        {
            CommitEdits();
            try
            {
                Jobs = BatchPlan.Create(OutputFolder.Text, rows);
                DialogResult = true;
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException ||
                ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                MessageBox.Show(this, ex.Message, "Проверьте параметры", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CommitEdits()
        {
            ModelsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            ModelsGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }
    }
}
