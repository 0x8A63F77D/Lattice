using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Lattice.FakeDaemon;

public sealed record Workload(string State, string Results, string Projects)
{
    public static Workload Create(string load)
    {
        int count = load switch
        {
            "small" => 200,
            "busy" => 2000,
            _ => throw new ArgumentException("Load must be small or busy.", nameof(load)),
        };
        XElement template = XElement.Parse(Fixture("get_state")).Element("client_state")!;
        XElement resultTemplate = XElement.Parse(Fixture("get_results")).Element("results")!.Element("result")!;
        var state = new XElement("client_state", template.Elements().Where(e =>
            e.Name.LocalName is not ("project" or "app" or "app_version" or "workunit" or "result")));
        var results = new XElement("results");
        var projects = new XElement("projects");
        for (int group = 0; group < count / 100; group++)
        {
            string url = $"https://fake-{group:D2}.invalid/";
            string appName = $"fake_app_{group:D2}";
            var project = new XElement(template.Element("project")!);
            project.SetElementValue("master_url", url);
            project.SetElementValue("project_name", $"Synthetic project {group:D2}");
            state.Add(project);
            projects.Add(new XElement(project));
            var app = new XElement(template.Element("app")!);
            app.SetElementValue("name", appName);
            state.Add(app);
            var version = new XElement(template.Element("app_version")!);
            version.SetElementValue("app_name", appName);
            version.Add(FileRef($"app_{group:D2}", "application", mainProgram: true),
                FileRef($"lib_{group:D2}", "library"));
            state.Add(version);
            for (int item = 0; item < 100; item++)
            {
                string name = $"fake_wu_{group:D2}_{item:D3}";
                var workunit = new XElement(template.Element("workunit")!);
                workunit.SetElementValue("name", name);
                workunit.SetElementValue("app_name", appName);
                for (int file = 0; file < 12; file++)
                    workunit.Add(FileRef($"f{group:D2}_{item:D3}_{file:D2}", $"in{file:D2}", optional: true));
                state.Add(workunit);
                var result = new XElement(resultTemplate);
                result.SetElementValue("name", name + "_0");
                result.SetElementValue("wu_name", name);
                result.SetElementValue("project_url", url);
                // Fixed future deadline keeps the synthetic fixture independent of wall-clock time.
                result.SetElementValue("report_deadline", 4_000_000_000L);
                state.Add(result);
                results.Add(new XElement(result));
            }
        }
        return new(Reply(state), Reply(results), Reply(projects));
    }

    // BOINC client/client_types.cpp FILE_REF::write, lines 1134-1153 (2026-11-29).
    // cs_statefile.cpp::write_state_gui emits refs through versions/workunits, not file_info.
    private static XElement FileRef(string name, string openName, bool mainProgram = false, bool optional = false) =>
        new("file_ref", new XElement("file_name", name), new XElement("open_name", openName),
            new XElement("copy_file"), mainProgram ? new XElement("main_program") : null,
            optional ? new XElement("optional") : null);

    public static string Messages(int after, TimeSpan elapsed, double rate, DateTimeOffset epoch)
    {
        if (!double.IsFinite(rate) || rate < 0)
            throw new ArgumentOutOfRangeException(nameof(rate));
        int last = checked((int)Math.Floor(Math.Max(0, elapsed.TotalSeconds) * rate));
        var messages = new XElement("msgs");
        XElement template = XElement.Parse(Fixture("get_messages")).Element("msgs")!.Element("msg")!;
        for (int seqno = Math.Max(0, after) + 1; seqno <= last; seqno++)
        {
            var message = new XElement(template);
            message.SetElementValue("seqno", seqno);
            message.SetElementValue("time", (epoch.ToUnixTimeMilliseconds() / 1000.0 + seqno / rate)
                .ToString("F6", CultureInfo.InvariantCulture));
            message.Element("body")!.ReplaceNodes(new XCData($"\nSynthetic polling message {seqno}\n"));
            messages.Add(message);
        }
        return Reply(messages);
    }

    public static string Fixture(string name)
    {
        using Stream stream = typeof(Workload).Assembly.GetManifestResourceStream(
            $"Lattice.FakeDaemon.Fixtures.{name}.xml")
            ?? throw new InvalidOperationException($"Missing fixture {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Reply(XElement payload) => new XElement("boinc_gui_rpc_reply", payload)
        .ToString(SaveOptions.DisableFormatting).Replace(" />", "/>", StringComparison.Ordinal);
}
