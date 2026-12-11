using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using RevitBatchLocalOpen;

namespace RevitDetachModels.Tests
{
    internal static class Program
    {
        private static int passed;

        [STAThread]
        private static int Main()
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-" + Guid.NewGuid());
            Directory.CreateDirectory(directory);
            try
            {
                Check("Windows output name and optional extension",
                    BatchPlan.NormalizeName(" Корпус 1 ") == "Корпус 1.rvt" &&
                    BatchPlan.NormalizeName("A.RVT") == "A.rvt");
                foreach (string invalid in new[] { "", ".rvt", "..", @"..\A", "A/B", "A.", "A:.rvt", "NUL.rvt", "COM1 .other" })
                    Expect<FormatException>("Reject output name [" + invalid + "]", () => BatchPlan.NormalizeName(invalid));

                var server = new ModelRow("rsn://host/Проект/Корпус.rvt");
                var ignored = new ModelRow(@"D:\Ignored.rvt") { Included = false, OutputName = "" };
                List<CopyJob> jobs = BatchPlan.Create(directory, new[] { server, ignored });
                Check("Plan uses source name and skips unselected models",
                    jobs.Count == 1 && jobs[0].Source == server.Source &&
                    jobs[0].Destination == Path.Combine(directory, "Корпус.rvt"));
                Expect<FormatException>("Require a selected model", () => BatchPlan.Create(directory, new[] { ignored }));
                Expect<FormatException>("Reject case-insensitive duplicates", () => BatchPlan.Create(directory,
                    new[] { server, new ModelRow("rsn://other/корпус.RVT") }));
                Expect<DirectoryNotFoundException>("Reject missing output directory",
                    () => BatchPlan.Create(Path.Combine(directory, "missing"), new[] { server }));

                CheckLocalPaths(directory, server);
                CheckSynchronizationTarget(directory, server);
                CheckServerPaths();
                CheckSetupWindow();
                Console.WriteLine(passed + " checks passed.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
            finally
            {
                Directory.Delete(directory);
            }
        }

        private static void CheckSynchronizationTarget(string directory, ModelRow server)
        {
            string destination = Path.Combine(directory, "Копия.rvt");
            BatchPlan.RequireDestinationCentralPath(Path.Combine(directory, "копия.RVT"), destination);
            Check("Allow synchronization with the new central path", true);
            Expect<InvalidOperationException>("Reject synchronization with the source server path",
                () => BatchPlan.RequireDestinationCentralPath(server.Source, destination));
            Expect<InvalidOperationException>("Reject synchronization with another central RVT",
                () => BatchPlan.RequireDestinationCentralPath(Path.Combine(directory, "Исходник.rvt"), destination));
            Expect<InvalidOperationException>("Reject synchronization without a central path",
                () => BatchPlan.RequireDestinationCentralPath(null, destination));
        }

        private static void CheckLocalPaths(string directory, ModelRow server)
        {
            string existing = Path.Combine(directory, "Корпус.rvt");
            string backup = Path.Combine(directory, "Корпус.0001.rvt");
            string collision = Path.Combine(directory, "Папка.rvt");
            try
            {
                File.WriteAllText(existing, "source");
                File.WriteAllText(backup, "backup");
                Expect<IOException>("Protect existing RVT", () => BatchPlan.Create(directory, new[] { server }));
                SourceList source = ModelSources.ResolveAsync(new[] { directory, existing }, "2024", "test",
                    CancellationToken.None).GetAwaiter().GetResult();
                Check("Local folder excludes numbered backups and duplicate paths",
                    source.Models.SequenceEqual(new[] { existing }) && source.Issues.Count == 0);

                Directory.CreateDirectory(collision);
                Expect<IOException>("Protect a directory at the destination", () => BatchPlan.Create(directory,
                    new[] { new ModelRow("rsn://host/Папка.rvt") }));
                Check("Planning does not write or replace the source", File.ReadAllText(existing) == "source");
            }
            finally
            {
                File.Delete(backup);
                File.Delete(existing);
                if (Directory.Exists(collision))
                    Directory.Delete(collision);
            }
        }

        private static void CheckServerPaths()
        {
            string folder = ModelSources.NormalizeServer(@"RSN://revit-test\Проект А\РД");
            Check("Normalize a pasted Revit Server folder", folder == "rsn://revit-test/Проект А/РД");
            string address = ModelSources.ServerContentsAddress(folder, "2022").AbsoluteUri;
            Check("Use the matching Revit Server endpoint", address.Contains("/RevitServerAdminRESTService2022/") &&
                address.EndsWith("/contents") && !address.Contains("Проект"));
            const string response = "{\"Models\":[{\"Name\":\"Д26.rvt\"},{\"Name\":\"ignored.txt\"}],\"Folders\":[{\"Name\":\"Архив\"}]}";
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(response)))
            {
                ServerFolder contents = ModelSources.ReadServerContents(stream, folder);
                Check("Read model and subfolder names from the server listing",
                    contents.Models.SequenceEqual(new[] { folder + "/Д26.rvt" }) &&
                    contents.Folders.SequenceEqual(new[] { folder + "/Архив" }));
            }
        }

        private static void CheckSetupWindow()
        {
            var window = new SetupWindow("2024", "test");
            try
            {
                var grid = (DataGrid)window.FindName("ModelsGrid");
                Check("Setup defaults to keeping worksets and offers an editable output name",
                    window.KeepWorksets && grid.Columns.Count == 3 &&
                    grid.Columns[1].IsReadOnly && !grid.Columns[2].IsReadOnly);
            }
            finally
            {
                window.Close();
            }
        }

        private static void Check(string name, bool condition)
        {
            if (!condition)
                throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name);
            passed++;
        }

        private static void Expect<T>(string name, Action action) where T : Exception
        {
            try
            {
                action();
            }
            catch (T)
            {
                Check(name, true);
                return;
            }
            Check(name, false);
        }
    }
}
