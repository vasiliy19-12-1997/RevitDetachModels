using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevitDetachModels
{
    public partial class ProgressWindow : Window, IExternalEventHandler
    {
        private readonly IList<CopyJob> jobs;
        private readonly bool keepWorksets;
        private readonly ExternalEvent request;
        private int processed;
        private int saved;
        private int synchronized;
        private int verified;
        private bool stopRequested;
        private bool finished;

        internal ProgressWindow(IList<CopyJob> jobs, bool keepWorksets)
        {
            InitializeComponent();
            this.jobs = jobs;
            this.keepWorksets = keepWorksets;
            request = ExternalEvent.Create(this);
            Progress.Maximum = jobs.Count;
            QueueNext();
        }

        private void QueueNext() => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RequestNext));

        private void RequestNext()
        {
            if (finished)
                return;
            if (stopRequested || processed == jobs.Count)
            {
                Finish();
                return;
            }

            Summary.Text = $"Модель {processed + 1} из {jobs.Count}";
            CurrentPath.Text = jobs[processed].Source;
            ExternalEventRequest status = request.Raise();
            if (status != ExternalEventRequest.Accepted)
            {
                Append("Revit не принял запрос на обработку (" + status + ").");
                Finish();
            }
        }

        void IExternalEventHandler.Execute(UIApplication app)
        {
            if (!stopRequested)
            {
                CopyJob job = jobs[processed];
                CopyResult result = ModelCopy.Run(app, job, keepWorksets);
                if (result.Saved)
                    saved++;
                if (result.Synchronized)
                    synchronized++;
                if (result.Verified)
                    verified++;
                Progress.Value = ++processed;

                string outcome = result.Verified ? "Проверено" : result.Saved ? "Сохранено, нужна проверка" : "Ошибка";
                Append($"{outcome} — {result.Detail}{Environment.NewLine}{job.Source}{Environment.NewLine}→ {job.Destination}");
                if (result.CloseIssue != null)
                {
                    Append(result.CloseIssue + " Пакет остановлен.");
                    stopRequested = true;
                }
            }
            QueueNext();
        }

        string IExternalEventHandler.GetName() => "Пакетное отсоединение моделей RVT";

        private void Append(string text)
        {
            Report.AppendText(text + Environment.NewLine + Environment.NewLine);
            Report.ScrollToEnd();
        }

        private void Finish()
        {
            finished = true;
            Summary.Text = $"Сохранено {saved}, синхронизировано {synchronized}, проверено {verified}, ошибок сохранения {processed - saved}, " +
                $"без обработки {jobs.Count - processed}.";
            CurrentPath.Text = "";
            ActionButton.Content = "Закрыть";
            ActionButton.IsEnabled = true;
        }

        private void RequestStop()
        {
            stopRequested = true;
            ActionButton.IsEnabled = false;
            ActionButton.Content = "Остановка…";
        }

        private void Action_Click(object sender, RoutedEventArgs e)
        {
            if (finished)
                Close();
            else
                RequestStop();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!finished)
            {
                e.Cancel = true;
                RequestStop();
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            request.Dispose();
            base.OnClosed(e);
        }
    }
}
