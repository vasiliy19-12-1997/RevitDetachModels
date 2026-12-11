using System;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitBatchLocalOpen;

namespace RevitDetachModels
{
    [Transaction(TransactionMode.Manual)]
    public sealed class DetachCommand : IExternalCommand
    {
        private static ProgressWindow activeWindow;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (activeWindow != null)
            {
                activeWindow.Activate();
                return Result.Succeeded;
            }

            UIApplication app = commandData.Application;
            var setup = new SetupWindow(app.Application.VersionNumber, app.Application.Username);
            new WindowInteropHelper(setup).Owner = app.MainWindowHandle;
            if (setup.ShowDialog() != true)
                return Result.Cancelled;

            var progress = new ProgressWindow(setup.Jobs, setup.KeepWorksets);
            new WindowInteropHelper(progress).Owner = app.MainWindowHandle;
            progress.Closed += (sender, args) => activeWindow = null;
            activeWindow = progress;
            progress.Show();
            return Result.Succeeded;
        }
    }

    public sealed class DetachAvailability : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
    }

    internal sealed class CopyResult
    {
        internal bool Saved { get; set; }
        internal bool Synchronized { get; set; }
        internal bool Verified { get; set; }
        internal string Detail { get; set; }
        internal string CloseIssue { get; set; }
    }

    internal static class ModelCopy
    {
        internal static CopyResult Run(UIApplication app, CopyJob job, bool keepWorksets)
        {
            var result = new CopyResult();
            Document document = null;
            string stage = "Проверка источника и назначения";
            try
            {
                BatchPlan.EnsureDestinationAvailable(job.Destination);
                bool server = ModelSources.IsServer(job.Source);
                bool sourceIsWorkshared = server;
                if (!server)
                {
                    using (BasicFileInfo sourceInfo = BasicFileInfo.Extract(job.Source))
                    {
                        if (sourceInfo.IsSavedInLaterVersion)
                            throw new InvalidOperationException("Модель сохранена в более новой версии Revit.");
                        sourceIsWorkshared = sourceInfo.IsWorkshared;
                    }
                }

                Document[] openDocuments = app.Application.Documents.Cast<Document>().ToArray();
                if (openDocuments.Any(open => string.Equals(open.PathName, job.Source, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Исходная модель уже открыта. Закройте её перед обработкой.");

                bool clearTransmitted = false;
                stage = "Открытие с отсоединением";
                using (ModelPath source = ModelPathUtils.ConvertUserVisiblePathToModelPath(job.Source))
                using (var options = new OpenOptions())
                {
                    options.DetachFromCentralOption = keepWorksets
                        ? DetachFromCentralOption.DetachAndPreserveWorksets
                        : DetachFromCentralOption.DetachAndDiscardWorksets;
                    if (keepWorksets && sourceIsWorkshared && !server)
                    {
                        using (TransmissionData data = TransmissionData.ReadTransmissionData(source))
                            clearTransmitted = data?.IsTransmitted == true;
                    }

                    Document opened = app.Application.OpenDocumentFile(source, options);
                    if (opened == null)
                        throw new InvalidOperationException("Revit не вернул открытый документ.");
                    if (openDocuments.Contains(opened))
                        throw new InvalidOperationException("Revit вернул ранее открытый документ. Закройте его и повторите.");
                    document = opened;
                }

                if (document.IsFamilyDocument || document.IsLinked)
                    throw new InvalidOperationException("Источник не является самостоятельной моделью проекта.");
                bool saveAsCentral = keepWorksets && sourceIsWorkshared;
                if (document.IsWorkshared != saveAsCentral || (saveAsCentral && !document.IsDetached))
                    throw new InvalidOperationException("Revit не подтвердил отсоединение с заданными параметрами.");

                stage = "Сохранение копии";
                BatchPlan.EnsureDestinationAvailable(job.Destination);
                using (var options = new SaveAsOptions { OverwriteExistingFile = false })
                {
                    if (saveAsCentral)
                    {
                        using (var worksharing = new WorksharingSaveAsOptions
                        {
                            SaveAsCentral = true,
                            ClearTransmitted = clearTransmitted
                        })
                            options.SetWorksharingOptions(worksharing);
                    }
                    document.SaveAs(job.Destination, options);
                    result.Saved = true;
                }

                stage = "Проверка сохранённой копии";
                using (BasicFileInfo info = BasicFileInfo.Extract(job.Destination))
                {
                    if (saveAsCentral)
                    {
                        if (!info.IsCentral)
                            throw new InvalidOperationException("Сохранённый RVT не является центральным файлом.");
                        BatchPlan.RequireDestinationCentralPath(info.CentralPath, job.Destination);
                    }
                    else if (info.IsWorkshared)
                    {
                        throw new InvalidOperationException("В сохранённой копии обнаружена совместная работа.");
                    }
                }

                if (saveAsCentral)
                {
                    stage = "Проверка центрального пути перед синхронизацией";
                    using (ModelPath central = document.GetWorksharingCentralModelPath())
                    {
                        if (!(central is FilePath))
                            throw new InvalidOperationException("Открытый документ не указывает на центральный RVT в папке назначения.");
                        BatchPlan.RequireDestinationCentralPath(
                            ModelPathUtils.ConvertModelPathToUserVisiblePath(central), job.Destination);
                    }

                    stage = "Синхронизация с новой центральной моделью";
                    SynchronizeAndRelinquish(document);
                    result.Synchronized = true;

                    stage = "Проверка освобождения рабочих наборов";
                    using (var collector = new FilteredWorksetCollector(document))
                    {
                        string[] editable = collector.ToWorksets()
                            .Where(workset => workset.Kind != WorksetKind.OtherWorkset && workset.IsEditable)
                            .Select(workset => workset.Name)
                            .ToArray();
                        if (editable.Length != 0)
                            throw new InvalidOperationException("У текущего пользователя остались наборы: " + string.Join(", ", editable));
                    }
                }

                result.Verified = true;
                result.Detail = saveAsCentral
                    ? "Новый центральный RVT синхронизирован, рабочие наборы текущего пользователя освобождены. Запрошено освобождение заимствованных элементов."
                    : "RVT без совместной работы";
            }
            catch (Exception ex)
            {
                result.Detail = stage + " — " + ex.Message;
            }
            finally
            {
                if (document != null)
                {
                    try
                    {
                        if (document.IsValidObject && !document.Close(false))
                            result.CloseIssue = "Revit не закрыл документ.";
                    }
                    catch (Exception ex)
                    {
                        result.CloseIssue = "Ошибка при закрытии документа — " + ex.Message;
                    }
                }
            }
            return result;
        }

        private static void SynchronizeAndRelinquish(Document document)
        {
            using (var transact = new TransactWithCentralOptions())
            using (var options = new SynchronizeWithCentralOptions())
            using (var relinquish = new RelinquishOptions(true))
            {
                transact.SetLockCallback(new SkipLockedCentral());
                options.SetRelinquishOptions(relinquish);
                document.SynchronizeWithCentral(transact, options);
            }
        }

        private sealed class SkipLockedCentral : ICentralLockedCallback
        {
            public bool ShouldWaitForLockAvailability() => false;
        }
    }
}
