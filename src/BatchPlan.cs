using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using RevitBatchLocalOpen;

namespace RevitDetachModels
{
    internal sealed class ModelRow
    {
        internal ModelRow(string source)
        {
            Source = source;
            OutputName = ModelSources.FileName(source);
        }

        public bool Included { get; set; } = true;
        public string Source { get; }
        public string OutputName { get; set; }
    }

    internal sealed class CopyJob
    {
        internal CopyJob(string source, string destination)
        {
            Source = source;
            Destination = destination;
        }

        internal string Source { get; }
        internal string Destination { get; }
    }

    internal static class BatchPlan
    {
        private static readonly Regex DeviceName = new Regex(
            @"^(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static List<CopyJob> Create(string folder, IEnumerable<ModelRow> rows)
        {
            string directory = ModelSources.GetFullFilePath(folder.Trim());
            if (!Directory.Exists(directory))
                throw new DirectoryNotFoundException("Выберите существующую папку назначения.");

            var jobs = new List<CopyJob>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModelRow row in rows)
            {
                if (!row.Included)
                    continue;

                string destination = Path.Combine(directory, NormalizeName(row.OutputName));
                if (!paths.Add(destination))
                    throw new FormatException("У нескольких копий одинаковое имя — " + destination);
                EnsureDestinationAvailable(destination);
                jobs.Add(new CopyJob(row.Source, destination));
            }

            if (jobs.Count == 0)
                throw new FormatException("Отметьте хотя бы одну модель.");

            return jobs;
        }

        internal static void EnsureDestinationAvailable(string destination)
        {
            if (File.Exists(destination) || Directory.Exists(destination))
                throw new IOException("По пути назначения уже есть файл или папка — " + destination);
        }

        internal static void RequireDestinationCentralPath(string centralPath, string destination)
        {
            if (!ModelSources.SameModelPath(centralPath, destination))
                throw new InvalidOperationException("Revit не подтвердил новый центральный путь. Записан путь: " +
                    (string.IsNullOrWhiteSpace(centralPath) ? "отсутствует" : centralPath));
        }

        internal static string NormalizeName(string raw)
        {
            string name = (raw ?? "").Trim();
            if (name.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);

            if (name.Length == 0 || name.EndsWith(".", StringComparison.Ordinal) ||
                name.EndsWith(" ", StringComparison.Ordinal) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                DeviceName.IsMatch(name))
                throw new FormatException("Недопустимое имя копии — «" + raw + "».");

            return name + ".rvt";
        }
    }
}
