using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Lattice.FakeDaemon;

public sealed record Workload(string State, string Results, string Projects)
{
    public static Workload Create(string load)
    {
        (int count, int target) = load switch
        {
            "small" => (200, 500_000),
            "busy" => (2000, 5_000_000),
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
            state.Add(version);
            for (int item = 0; item < 100; item++)
            {
                string name = $"fake_wu_{group:D2}_{item:D3}";
                var workunit = new XElement(template.Element("workunit")!);
                workunit.SetElementValue("name", name);
                workunit.SetElementValue("app_name", appName);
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
        // Real BOINC workunits may carry command_line metadata. Distribute synthetic ASCII
        // metadata across workunits to control wire size without adding extra task rows.
        int remaining = target - Encoding.UTF8.GetByteCount(Reply(state));
        int padding = Math.Max(0, remaining / count - "<command_line></command_line>".Length);
        foreach (XElement workunit in state.Elements("workunit"))
            workunit.Add(new XElement("command_line", new string('x', padding)));
        return new(Reply(state), Reply(results), Reply(projects));
    }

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
