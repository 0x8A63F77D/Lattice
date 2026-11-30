using System.Text;
using System.Xml.Linq;
using System.Net;
using System.Net.Sockets;
using Lattice.Boinc.GuiRpc;
using Lattice.FakeDaemon;
using Xunit;

namespace Lattice.Tests;

public class FakeDaemonTests
{
    [Theory]
    [InlineData("")]
    [InlineData("measurement-password")]
    public async Task Real_client_can_read_all_polling_ops_and_authentication_is_checked(string password)
    {
        await using var fleet = new DaemonFleet(0, 1, Workload.Create("small"), password);
        int port = Assert.Single(fleet.Ports);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var client = new BoincGuiRpcClient();
        await client.ConnectAsync("127.0.0.1", port, timeout.Token);
        if (password.Length > 0)
        {
            Assert.False(await client.AuthorizeAsync("wrong-password", timeout.Token));
            await Assert.ThrowsAsync<BoincUnauthorizedException>(() => client.GetStateAsync(timeout.Token));
            Assert.True(await client.AuthorizeAsync(password, timeout.Token));
        }
        Assert.Equal(8, (await client.ExchangeVersionsAsync(timeout.Token)).Major);
        Assert.Equal(200, (await client.GetStateAsync(timeout.Token)).Results.Count);
        Assert.Equal(200, (await client.GetResultsAsync(ct: timeout.Token)).Count);
        CcStatus status = await client.GetCcStatusAsync(timeout.Token);
        Assert.Equal(RunMode.Auto, status.TaskMode);
        Assert.Equal(SuspendReason.NotSuspended, status.TaskSuspendReason);
        var projects = await client.GetProjectStatusAsync(timeout.Token);
        Assert.Equal(2, projects.Count);
        var transfers = await client.GetFileTransfersAsync(timeout.Token);
        Assert.Equal(6, transfers.Count);
        Assert.All(transfers, t => Assert.Contains(t.ProjectUrl, projects.Select(p => p.MasterUrl)));
        var statistics = await client.GetStatisticsAsync(timeout.Token);
        Assert.Equal(2, statistics.Count);
        Assert.All(statistics, s =>
        {
            Assert.Contains(s.MasterUrl, projects.Select(p => p.MasterUrl));
            Assert.Equal(90, s.Daily.Count);
        });
        var all = await client.GetResultsAsync(ct: timeout.Token);
        Assert.Equal(20, all.Count(r => r.ActiveTask is not null));
        Assert.Equal(140, all.Count(r => r.ActiveTask is null && r.State == ResultState.FilesDownloaded));
        Assert.Equal(40, all.Count(r => r.ReadyToReport && r.State == ResultState.FilesUploaded));
        Assert.Equal(all.Where(r => r.ActiveTask is not null), await client.GetResultsAsync(true, timeout.Token));
        Assert.Empty(await client.GetMessagesAsync(int.MaxValue - 1, timeout.Token));
    }

    // Existing canned shapes mirror client/gui_rpc_server_ops.cpp's handle_get_state /
    // handle_get_results and client/client_msgs.cpp MESSAGE_DESCS::write (CDATA bodies).
    [Theory]
    [InlineData("small", 200_000, 200)]
    [InlineData("busy", 5_000_000, 4500)]
    public void Workload_has_target_size_and_consistent_typed_references(string load, int bytes, int count)
    {
        Workload data = Workload.Create(load);
        if (load == "busy") Assert.InRange(Encoding.UTF8.GetByteCount(data.State), bytes * 0.9, bytes * 1.1);
        else Assert.True(Encoding.UTF8.GetByteCount(data.State) >= bytes);
        XElement root = RpcReplyParser.Parse(data.State);
        Assert.InRange(root.DescendantNodes().OfType<XText>().Max(text => text.Value.Length), 0, 256);
        Assert.Empty(root.Descendants("command_line"));
        Assert.Empty(root.Descendants("file_info"));
        Assert.True(root.Descendants().Count() >= (load == "busy" ? 123_000 : 5_500));
        Assert.Equal(new[] { 2 }, root.Descendants("workunit").Select(wu => wu.Elements("file_ref").Count()).Distinct());
        Assert.All(root.Descendants("app_version"), av =>
        {
            Assert.Equal(2, av.Elements("file_ref").Count());
            Assert.Single(av.Elements("file_ref").Where(r => r.Element("main_program") is not null));
        });
        XElement[] refs = root.Descendants("file_ref").ToArray();
        Assert.Equal(refs.Length, refs.Select(r => (string)r.Element("file_name")!).Distinct().Count());
        Assert.All(refs, r => Assert.All(r.Elements(), e =>
            Assert.Contains(e.Name.LocalName, new[] { "file_name", "open_name", "main_program", "copy_file", "optional" })));
        CcState state = CcState.Parse(RpcReplyParser.RequireContainer(root, "client_state", "get_state"));
        Assert.Equal(count, state.Results.Count);
        Assert.Equal(count, state.Workunits.Count);
        Assert.Equal(count, state.Results.Select(r => r.Name).Distinct().Count());
        Assert.Equal(count, state.Workunits.Select(w => w.Name).Distinct().Count());
        Assert.All(state.Results, r =>
        {
            Assert.Single(state.Workunits.Where(w => w.Name == r.WorkunitName));
            Assert.Single(state.Projects.Where(p => p.MasterUrl == r.ProjectUrl));
        });
        Assert.All(state.Workunits, w => Assert.Single(state.Apps.Where(a => a.Name == w.AppName)));
        Assert.All(state.AppVersions, v => Assert.Single(state.Apps.Where(a => a.Name == v.AppName)));
        Result[] delta = RpcReplyParser.Parse(data.Results).Element("results")!.Elements("result")
            .Select(Result.Parse).ToArray();
        Assert.Equal(state.Results, delta);
        Assert.DoesNotContain(" />", data.State);
        Assert.Equal(state.Projects.Select(p => p.MasterUrl),
            RpcReplyParser.Parse(data.Projects).Element("projects")!.Elements("project")
                .Select(p => (string)p.Element("master_url")!));
    }

    [Theory]
    [InlineData("workunit", "version_num,rsc_fpops_bound,rsc_memory_bound,rsc_disk_bound")]
    [InlineData("app", "non_cpu_intensive")]
    [InlineData("app_version", "avg_ncpus,flops")]
    [InlineData("result", "plan_class")]
    [InlineData("active_task", "virtual_size,working_set_size_smoothed,progress_rate")]
    [InlineData("project", "symstore,user_name,team_name,host_venue,email_hash,cross_project_id,external_cpid,cpid_time,user_create_time,rpc_seqno,userid,teamid,hostid,host_create_time,nrpc_failures,master_fetch_failures,min_rpc_time,next_rpc_time,rec,rec_time,disk_usage,disk_share,desired_disk_usage,duration_correction_factor,sched_rpc_pending,send_time_stats_log,send_job_log,njobs_success,njobs_error,elapsed_time,last_rpc_time,rsc_backoff_time,rsc_backoff_interval,sched_priority,project_files_downloaded_time,project_dir")]
    public void Synthetic_CPU_profile_includes_upstream_unconditional_fields(string container, string fields)
    {
        // BOINC mirror 9e916855cdb9a85aecb11ce426a6784ff9a1d0d0 emitters; see README permalinks.
        Workload workload = Workload.Create("small");
        XElement root = XElement.Parse(container == "project" ? workload.Projects : workload.State);
        Assert.All(root.Descendants(container), e =>
        {
            foreach (string field in fields.Split(',')) Assert.NotNull(e.Element(field));
        });
        Assert.All(root.Descendants("workunit").Elements("file_ref"), reference =>
        {
            Assert.Null(reference.Element("optional"));
            Assert.Null(reference.Element("copy_file"));
        });
    }

    [Fact]
    public void Reply_keeps_CDATA_literal_while_serializing_compact_empty_tags()
    {
        const string literal = "value /> & <authorized /> stays literal";
        string reply = Workload.Reply(new XElement("msgs", new XElement("empty"), new XCData(literal)));
        Assert.Contains("<empty/>", reply);
        Assert.Contains("<![CDATA[" + literal + "]]>", reply);
        Assert.Equal(literal, XElement.Parse(reply).Element("msgs")!.Value);
    }

    [Fact]
    public async Task Fleet_ports_have_independent_connections_and_authentication()
    {
        await using var fleet = new DaemonFleet(0, 2, Workload.Create("small"), "secret");
        Assert.Equal(2, fleet.Ports.Distinct().Count());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var first = new BoincGuiRpcClient();
        await using var second = new BoincGuiRpcClient();
        await first.ConnectAsync("127.0.0.1", fleet.Ports[0], timeout.Token);
        await second.ConnectAsync("127.0.0.1", fleet.Ports[1], timeout.Token);
        Assert.True(await first.AuthorizeAsync("secret", timeout.Token));
        await Assert.ThrowsAsync<BoincUnauthorizedException>(() => second.GetStateAsync(timeout.Token));
        Assert.True(await second.AuthorizeAsync("secret", timeout.Token));
        Assert.Equal(200, (await first.GetResultsAsync(ct: timeout.Token)).Count);
        Assert.Equal(20, (await second.GetResultsAsync(true, timeout.Token)).Count);
        await first.DisposeAsync();
        Assert.Equal(2, (await second.GetProjectStatusAsync(timeout.Token)).Count);
    }

    [Fact]
    public async Task Unsupported_operation_returns_an_error_element()
    {
        XElement reply = await RawReply("<unsupported/>");
        Assert.Equal("error", Assert.Single(reply.Elements()).Name.LocalName);
    }

    [Theory]
    [InlineData("<active_only/>", 20)]
    [InlineData("<active_only> TRUE </active_only>", 20)]
    [InlineData("<active_only> 1 </active_only>", 20)]
    [InlineData("<active_only>0</active_only>", 200)]
    public async Task Active_only_uses_BOINC_boolean_tag_semantics(string flag, int count)
    {
        XElement reply = await RawReply("<get_results>" + flag + "</get_results>");
        Assert.Equal(count, reply.Element("results")!.Elements("result").Count());
    }

    private static async Task<XElement> RawReply(string op)
    {
        await using var fleet = new DaemonFleet(0, 1, Workload.Create("small"));
        int port = Assert.Single(fleet.Ports);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var socket = new TcpClient();
        await socket.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        NetworkStream stream = socket.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes("<boinc_gui_rpc_request>" + op + "</boinc_gui_rpc_request>\x03"), timeout.Token);
        var frame = new List<byte>();
        byte[] next = new byte[1];
        while (await stream.ReadAsync(next, timeout.Token) == 1 && next[0] != 3) frame.Add(next[0]);
        return XElement.Parse(Encoding.UTF8.GetString(frame.ToArray()));
    }

    [Fact]
    public void Messages_are_monotonic_filtered_and_generated_at_configured_rate()
    {
        DateTimeOffset epoch = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        Message[] Read(int after, int seconds, double rate) => RpcReplyParser.Parse(
            Workload.Messages(after, TimeSpan.FromSeconds(seconds), rate, epoch))
            .Element("msgs")!.Elements("msg").Select(Message.Parse).ToArray();
        Assert.Equal([1, 2, 3, 4, 5, 6], Read(0, 3, 2).Select(m => m.Seqno));
        Assert.Equal([5, 6], Read(4, 3, 2).Select(m => m.Seqno));
        Assert.Empty(Read(6, 3, 2));
        Assert.Empty(Read(0, 30, 0));
        Assert.Equal(epoch.AddSeconds(3), Read(5, 3, 2).Single().Timestamp);
    }
}
