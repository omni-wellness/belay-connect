using System.Net;

namespace BelayConnect.Windows;

/// <summary>
/// Windows Firewall rules for the tunnel address: the gateway may reach the command port, and nothing may reach anything
/// else there. File sharing, remote desktop and the controller's own port stay closed to the tunnel. Block rules win over
/// allow rules in Windows Firewall, so another program's broad "allow" does not open them.
/// </summary>
public static class Firewall
{
    public const int CommandPort = 7443;
    private const string Group = "Belay Connect";
    private const int Tcp = 6, Udp = 17, Icmp = 1, Inbound = 1, Block = 0, Allow = 1, AllProfiles = int.MaxValue;

    public static void Apply(IPAddress address, IPAddress gateway)
    {
        Remove();
        var here = address + "/32";
        Add("Belay Connect commands", Allow, Tcp, here, gateway + "/32", CommandPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("Belay Connect other TCP", Block, Tcp, here, "*", $"0-{CommandPort - 1},{CommandPort + 1}-65535");
        Add("Belay Connect UDP", Block, Udp, here, "*", "*");
        Add("Belay Connect ICMP", Block, Icmp, here, "*", null);
    }

    private static dynamic Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;

    private static void Add(string name, int action, int protocol, string local, string remote, string? ports)
    {
        dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
        rule.Name = name;
        rule.Grouping = Group;
        rule.Direction = Inbound;
        rule.Action = action;
        rule.Protocol = protocol;
        rule.LocalAddresses = local;
        rule.RemoteAddresses = remote;
        if (ports is not null) rule.LocalPorts = ports;
        rule.Profiles = AllProfiles;
        rule.Enabled = true;
        Policy().Rules.Add(rule);
    }

    public static void Remove()
    {
        dynamic rules = Policy().Rules;
        var names = new List<string>();
        foreach (dynamic rule in rules)
            if ((string?)rule.Grouping == Group) names.Add((string)rule.Name);
        foreach (var name in names) rules.Remove(name);
    }
}
