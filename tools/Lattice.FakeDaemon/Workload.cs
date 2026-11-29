using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Lattice.FakeDaemon;

public sealed record Workload(string State, string Results, string Projects)
{
    public string Statistics { get; init; } = "";
    public string Transfers { get; init; } = "";
    public string ActiveResults { get; init; } = "";
    public string Status { get; init; } = "";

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
        var statistics = new XElement("statistics");
        var transfers = new XElement("file_transfers");
        XElement status = XElement.Parse(Fixture("get_cc_status")).Element("cc_status")!;
        status.SetElementValue("task_suspend_reason", 0);
        for (int group = 0; group < count / 100; group++)
        {
            string url = $"https://fake-{group:D2}.invalid/";
            string appName = $"fake_app_{group:D2}";
            var project = new XElement(template.Element("project")!);
            project.SetElementValue("master_url", url);
            project.SetElementValue("project_name", $"Synthetic project {group:D2}");
            state.Add(project);
            projects.Add(new XElement(project));
            statistics.Add(ProjectStatistics(url, group));
            foreach (XElement canned in XElement.Parse(Fixture("get_file_transfers")).Element("file_transfers")!.Elements())
            {
                var transfer = new XElement(canned);
                transfer.SetElementValue("project_url", url);
                transfer.SetElementValue("project_name", (string)project.Element("project_name")!);
                transfer.SetElementValue("name", $"p{group:D2}_" + (string)canned.Element("name")!);
                foreach (XElement endpoint in transfer.Descendants("url")) endpoint.Value = url + "upload_handler";
                transfers.Add(transfer);
            }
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
                for (int file = 0; file < 18; file++)
                    workunit.Add(FileRef($"f{group:D2}_{item:D3}_{file:D2}", $"in{file:D2}", optional: true));
                state.Add(workunit);
                var result = new XElement(resultTemplate);
                result.SetElementValue("name", name + "_0");
                result.SetElementValue("wu_name", name);
                result.SetElementValue("project_url", url);
                // Fixed future deadline keeps the synthetic fixture independent of wall-clock time.
                result.SetElementValue("report_deadline", 4_000_000_000L);
                // Ten running, seventy queued, twenty uploaded/ready-to-report per project.
                if (item >= 10) result.Element("active_task")!.Remove();
                if (item >= 80)
                {
                    result.SetElementValue("state", 5);
                    result.SetElementValue("final_cpu_time", 12000);
                    result.SetElementValue("final_elapsed_time", 12500);
                    result.SetElementValue("estimated_cpu_time_remaining", 0);
                    result.Add(new XElement("ready_to_report"));
                }
                state.Add(result);
                results.Add(new XElement(result));
            }
        }
        return new(Reply(state), Reply(results), Reply(projects))
        {
            Statistics = Reply(statistics), Transfers = Reply(transfers), Status = Reply(status),
            ActiveResults = Reply(new XElement("results", results.Elements().Where(r => r.Element("active_task") is not null))),
        };
    }

    // Same five daily fields as client/project.cpp PROJECT::write_statistics and the fixture.
    private static XElement ProjectStatistics(string url, int group) => new("project_statistics",
        new XElement("master_url", url), Enumerable.Range(0, 90).Select(day => new XElement("daily_statistics",
            new XElement("day", 1_750_982_400L + day * 86400L),
            new XElement("user_total_credit", 1_000_000 + group * 10_000 + day * 4200),
            new XElement("user_expavg_credit", 3500 + group * 10 + day * 2),
            new XElement("host_total_credit", 200_000 + group * 1000 + day * 1500),
            new XElement("host_expavg_credit", 1200 + group * 5 + day))));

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

    public static string Reply(XElement payload)
    {
        var text = new StringBuilder();
        using (XmlWriter writer = XmlWriter.Create(text, new XmlWriterSettings
        {
            OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.None,
        }))
            WriteElement(new XElement("boinc_gui_rpc_reply", payload), writer);
        return text.ToString();
    }

    private static void WriteElement(XElement element, XmlWriter writer)
    {
        if (element.IsEmpty)
        {
            // Only remove the serializer's FINAL empty-tag delimiter space. No text,
            // CDATA or attribute value is ever searched/replaced.
            string empty = element.ToString(SaveOptions.DisableFormatting);
            writer.WriteRaw(empty.EndsWith(" />", StringComparison.Ordinal) ? empty[..^3] + "/>" : empty);
            return;
        }
        writer.WriteStartElement(element.GetPrefixOfNamespace(element.Name.Namespace), element.Name.LocalName, element.Name.NamespaceName);
        foreach (XAttribute attribute in element.Attributes())
            writer.WriteAttributeString(attribute.IsNamespaceDeclaration ? "xmlns" : element.GetPrefixOfNamespace(attribute.Name.Namespace),
                attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
        foreach (XNode node in element.Nodes())
            if (node is XElement child) WriteElement(child, writer);
            else node.WriteTo(writer);
        writer.WriteFullEndElement();
    }
}
