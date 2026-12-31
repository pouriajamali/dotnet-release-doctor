namespace ReleaseDoctor;

internal static class ReportFiles
{
    internal static void Write(string output, string plain, string json)
    {
        static void Fresh(string path, string content)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            stream.Write(Contract.Utf8(content));
        }

        Fresh(Path.Combine(output, "report.txt.pending"), plain);
        Fresh(Path.Combine(output, "summary.json.pending"), json);
        File.Move(Path.Combine(output, "report.txt.pending"), Path.Combine(output, "report.txt"));
        File.Move(Path.Combine(output, "summary.json.pending"), Path.Combine(output, "summary.json"));
    }
}
