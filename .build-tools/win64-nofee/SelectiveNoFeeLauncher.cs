using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

internal static class SelectiveNoFeeLauncher
{
    private const string SinkJob =
        "{\"id\":null,\"method\":\"mining.notify\",\"params\":" +
        "{\"job_id\":\"local-sink\",\"header\":" +
        "\"010000000000000000000000000000000000000000000000000000000000" +
        "0000000000003f3e3d3c3b3a393837363534333231302f2e2d2c2b2a292827" +
        "2625242322212000f15365ffff001e\",\"height\":100,\"target\":" +
        "\"0000003fffffffffffffffffffffffffffffffffffffffffffffffffffff" +
        "ffff\",\"cert_version\":3}}\n";

    private static readonly object LogLock = new object();
    private static int SinkConnections;

    private sealed class AllowedEndpoint
    {
        public string Host;
        public int Port;
        public HashSet<string> Addresses = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
    }

    private static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                File.AppendAllText(
                    Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory,
                        "onezerominer-nofee.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                    " " + message + Environment.NewLine);
            }
        }
        catch
        {
        }
    }

    private static string Quote(string value)
    {
        if (value.Length > 0 &&
            value.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            return value;

        StringBuilder result = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }
            if (character == '"')
            {
                result.Append('\\', backslashes * 2 + 1);
                result.Append('"');
                backslashes = 0;
                continue;
            }
            if (backslashes > 0)
                result.Append('\\', backslashes);
            result.Append(character);
            backslashes = 0;
        }
        if (backslashes > 0)
            result.Append('\\', backslashes * 2);
        result.Append('"');
        return result.ToString();
    }

    private static string JoinArguments(List<string> arguments)
    {
        StringBuilder result = new StringBuilder();
        for (int index = 0; index < arguments.Count; index++)
        {
            if (index > 0)
                result.Append(' ');
            result.Append(Quote(arguments[index]));
        }
        return result.ToString();
    }

    private static bool HasOption(List<string> arguments, string name)
    {
        foreach (string argument in arguments)
        {
            if (argument == name ||
                argument.StartsWith(
                    name + "=",
                    StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsPoolOption(string value)
    {
        return value == "-o" ||
               value == "--pool" ||
               value == "--o2" ||
               value == "--pool2";
    }

    private static string InlinePoolValue(string value)
    {
        string[] prefixes =
        {
            "-o=",
            "--pool=",
            "--o2=",
            "--pool2="
        };
        foreach (string prefix in prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return value.Substring(prefix.Length);
        }
        return null;
    }

    private static string RemoveScheme(string endpoint)
    {
        int scheme = endpoint.IndexOf("://", StringComparison.Ordinal);
        return scheme >= 0 ? endpoint.Substring(scheme + 3) : endpoint;
    }

    private static AllowedEndpoint ParseEndpoint(string value)
    {
        string endpoint = RemoveScheme(value.Trim());
        int slash = endpoint.IndexOf('/');
        if (slash >= 0)
            endpoint = endpoint.Substring(0, slash);

        int at = endpoint.LastIndexOf('@');
        if (at >= 0)
            endpoint = endpoint.Substring(at + 1);

        string host;
        string portText;
        if (endpoint.StartsWith("[", StringComparison.Ordinal))
        {
            int bracket = endpoint.IndexOf(']');
            if (bracket < 0 ||
                bracket + 2 > endpoint.Length ||
                endpoint[bracket + 1] != ':')
                return null;
            host = endpoint.Substring(1, bracket - 1);
            portText = endpoint.Substring(bracket + 2);
        }
        else
        {
            int colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || colon == endpoint.Length - 1)
                return null;
            host = endpoint.Substring(0, colon);
            portText = endpoint.Substring(colon + 1);
        }

        int port;
        if (!Int32.TryParse(
            portText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out port) ||
            port < 1 ||
            port > 65535)
            return null;

        AllowedEndpoint result = new AllowedEndpoint();
        result.Host = host;
        result.Port = port;
        try
        {
            IPAddress[] addresses = Dns.GetHostAddresses(host);
            foreach (IPAddress address in addresses)
                result.Addresses.Add(address.ToString());
        }
        catch
        {
        }
        return result;
    }

    private static void AddPoolValue(
        string raw,
        List<AllowedEndpoint> result)
    {
        if (String.IsNullOrWhiteSpace(raw))
            return;

        foreach (string item in raw.Split(','))
        {
            AllowedEndpoint endpoint = ParseEndpoint(item);
            if (endpoint != null)
                result.Add(endpoint);
        }
    }

    private static List<AllowedEndpoint> ParseAllowedEndpoints(
        List<string> arguments)
    {
        List<AllowedEndpoint> result = new List<AllowedEndpoint>();
        for (int index = 0; index < arguments.Count; index++)
        {
            string value = arguments[index];
            string inline = InlinePoolValue(value);
            if (inline != null)
            {
                AddPoolValue(inline, result);
                continue;
            }
            if (!IsPoolOption(value))
                continue;

            int valueIndex = index + 1;
            while (valueIndex < arguments.Count &&
                   !arguments[valueIndex].StartsWith(
                       "-",
                       StringComparison.Ordinal))
            {
                AddPoolValue(arguments[valueIndex], result);
                valueIndex++;
            }
            index = valueIndex - 1;
        }
        return result;
    }

    private static bool EndpointMatches(
        string host,
        int port,
        List<AllowedEndpoint> allowed)
    {
        foreach (AllowedEndpoint endpoint in allowed)
        {
            if (endpoint.Port != port)
                continue;
            if (String.Equals(
                endpoint.Host,
                host,
                StringComparison.OrdinalIgnoreCase))
                return true;
            if (endpoint.Addresses.Contains(host))
                return true;

            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(host);
                foreach (IPAddress address in addresses)
                {
                    if (endpoint.Addresses.Contains(
                        address.ToString()))
                        return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    private static byte[] ReadExact(
        NetworkStream stream,
        int count)
    {
        byte[] result = new byte[count];
        int received = 0;
        while (received < count)
        {
            int read = stream.Read(
                result,
                received,
                count - received);
            if (read <= 0)
                throw new EndOfStreamException();
            received += read;
        }
        return result;
    }

    private static void SendSocksReply(
        NetworkStream stream,
        byte reply)
    {
        byte[] response =
        {
            0x05, reply, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x00,
            0x00, 0x00
        };
        stream.Write(response, 0, response.Length);
    }

    private static string ReadAddress(
        NetworkStream stream,
        byte addressType)
    {
        if (addressType == 0x01)
        {
            byte[] address = ReadExact(stream, 4);
            return new IPAddress(address).ToString();
        }
        if (addressType == 0x03)
        {
            int length = ReadExact(stream, 1)[0];
            byte[] address = ReadExact(stream, length);
            return Encoding.UTF8.GetString(address);
        }
        if (addressType == 0x04)
        {
            byte[] address = ReadExact(stream, 16);
            return new IPAddress(address).ToString();
        }
        throw new InvalidDataException("Unsupported SOCKS5 address type.");
    }

    private static TcpClient ConnectWithTimeout(
        string host,
        int port)
    {
        TcpClient client = new TcpClient();
        IAsyncResult pending = client.BeginConnect(host, port, null, null);
        if (!pending.AsyncWaitHandle.WaitOne(15000))
        {
            client.Close();
            throw new TimeoutException("Upstream connection timed out.");
        }
        client.EndConnect(pending);
        return client;
    }

    private static void CopyStream(
        NetworkStream source,
        NetworkStream destination)
    {
        byte[] buffer = new byte[32 * 1024];
        try
        {
            while (true)
            {
                int read = source.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                    break;
                destination.Write(buffer, 0, read);
            }
        }
        catch
        {
        }
        try
        {
            destination.Close();
        }
        catch
        {
        }
    }

    private static string JsonValue(
        string line,
        string property,
        bool quoted)
    {
        string marker = "\"" + property + "\":";
        int start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += marker.Length;
        if (quoted)
        {
            if (start >= line.Length || line[start] != '"')
                return null;
            start++;
            int end = line.IndexOf('"', start);
            return end < 0 ? null : line.Substring(start, end - start);
        }

        int comma = line.IndexOf(',', start);
        int brace = line.IndexOf('}', start);
        int endIndex;
        if (comma < 0)
            endIndex = brace;
        else if (brace < 0)
            endIndex = comma;
        else
            endIndex = Math.Min(comma, brace);
        return endIndex < 0
            ? null
            : line.Substring(start, endIndex - start).Trim();
    }

    private static void HandleSinkClient(object state)
    {
        TcpClient client = (TcpClient)state;
        int connectionNumber = Interlocked.Increment(ref SinkConnections);
        Log("Opened local sink #" + connectionNumber);
        try
        {
            using (client)
            using (StreamReader reader = new StreamReader(
                client.GetStream(),
                new UTF8Encoding(false),
                false,
                4096,
                true))
            using (StreamWriter writer = new StreamWriter(
                client.GetStream(),
                new UTF8Encoding(false),
                4096,
                true))
            {
                writer.NewLine = "\n";
                writer.AutoFlush = true;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0)
                        continue;
                    string method = JsonValue(line, "method", true);
                    string id = JsonValue(line, "id", false);
                    if (String.IsNullOrEmpty(id) || id == "null")
                        continue;

                    if (method == "mining.subscribe")
                    {
                        writer.WriteLine(
                            "{\"id\":" + id +
                            ",\"result\":[[\"mining.set_difficulty\"," +
                            "\"subscription\"],[\"mining.notify\"," +
                            "\"subscription\"]],\"error\":null}");
                        writer.WriteLine(
                            "{\"id\":null,\"method\":" +
                            "\"mining.set_difficulty\"," +
                            "\"params\":[1]}");
                    }
                    else if (method == "mining.authorize")
                    {
                        writer.WriteLine(
                            "{\"id\":" + id +
                            ",\"result\":true,\"error\":null," +
                            "\"type\":\"v2\"}");
                        writer.Write(SinkJob);
                    }
                    else
                    {
                        writer.WriteLine(
                            "{\"id\":" + id +
                            ",\"result\":true,\"error\":null}");
                    }
                }
            }
        }
        catch
        {
        }
    }

    private static TcpListener StartSink()
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Thread acceptThread = new Thread(
            delegate()
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = listener.AcceptTcpClient();
                    }
                    catch
                    {
                        break;
                    }
                    ThreadPool.QueueUserWorkItem(
                        HandleSinkClient,
                        client);
                }
            });
        acceptThread.IsBackground = true;
        acceptThread.Start();
        Log("Local sink listening on 127.0.0.1:" +
            ((IPEndPoint)listener.LocalEndpoint).Port);
        return listener;
    }

    private static void HandleProxyClient(
        object state,
        List<AllowedEndpoint> allowed,
        int sinkPort)
    {
        TcpClient client = (TcpClient)state;
        TcpClient upstream = null;
        try
        {
            client.NoDelay = true;
            NetworkStream stream = client.GetStream();
            byte[] greeting = ReadExact(stream, 2);
            if (greeting[0] != 0x05)
                return;
            ReadExact(stream, greeting[1]);
            byte[] greetingReply = { 0x05, 0x00 };
            stream.Write(greetingReply, 0, greetingReply.Length);

            byte[] request = ReadExact(stream, 4);
            if (request[0] != 0x05 || request[1] != 0x01)
            {
                SendSocksReply(stream, 0x07);
                return;
            }
            string targetHost = ReadAddress(stream, request[3]);
            byte[] portBytes = ReadExact(stream, 2);
            int targetPort = (portBytes[0] << 8) | portBytes[1];
            if (!EndpointMatches(
                targetHost,
                targetPort,
                allowed))
            {
                Log("Redirected non-user connection: " +
                    targetHost + ":" + targetPort);
                targetHost = IPAddress.Loopback.ToString();
                targetPort = sinkPort;
            }

            upstream = ConnectWithTimeout(targetHost, targetPort);
            upstream.NoDelay = true;
            SendSocksReply(stream, 0x00);
            NetworkStream upstreamStream = upstream.GetStream();
            Thread responseThread = new Thread(
                delegate()
                {
                    CopyStream(upstreamStream, stream);
                });
            responseThread.IsBackground = true;
            responseThread.Start();
            CopyStream(stream, upstreamStream);
        }
        catch
        {
        }
        finally
        {
            try
            {
                client.Close();
            }
            catch
            {
            }
            if (upstream != null)
            {
                try
                {
                    upstream.Close();
                }
                catch
                {
                }
            }
        }
    }

    private static TcpListener StartProxy(
        List<AllowedEndpoint> allowed,
        int sinkPort)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Thread acceptThread = new Thread(
            delegate()
            {
                while (true)
                {
                    TcpClient client;
                    try
                    {
                        client = listener.AcceptTcpClient();
                    }
                    catch
                    {
                        break;
                    }
                    ThreadPool.QueueUserWorkItem(
                        delegate(object state)
                        {
                            HandleProxyClient(
                                state,
                                allowed,
                                sinkPort);
                        },
                        client);
                }
            });
        acceptThread.IsBackground = true;
        acceptThread.Start();
        Log("Selective proxy listening on 127.0.0.1:" +
            ((IPEndPoint)listener.LocalEndpoint).Port);
        return listener;
    }

    private static Process StartCore(
        string corePath,
        string directory,
        List<string> arguments)
    {
        ProcessStartInfo start = new ProcessStartInfo();
        start.FileName = corePath;
        start.Arguments = JoinArguments(arguments);
        start.WorkingDirectory = directory;
        start.UseShellExecute = false;
        return Process.Start(start);
    }

    private static int Main(string[] args)
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        string corePath = Path.Combine(
            directory,
            "onezerominer-core.exe");
        if (!File.Exists(corePath))
        {
            Console.Error.WriteLine("Missing onezerominer-core.exe.");
            return 2;
        }

        List<string> arguments = new List<string>(args);
        Log("Launcher started");

        if (HasOption(arguments, "--proxy"))
        {
            Console.Error.WriteLine(
                "This launcher already uses its own selective proxy. " +
                "Remove --proxy.");
            return 4;
        }

        List<AllowedEndpoint> allowed =
            ParseAllowedEndpoints(arguments);
        if (allowed.Count == 0)
        {
            Process passThrough = StartCore(
                corePath,
                directory,
                arguments);
            passThrough.WaitForExit();
            return passThrough.ExitCode;
        }

        TcpListener sink = StartSink();
        int sinkPort = ((IPEndPoint)sink.LocalEndpoint).Port;
        TcpListener proxy = StartProxy(allowed, sinkPort);
        int proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;

        arguments.Add("--proxy");
        arguments.Add("127.0.0.1:" + proxyPort);
        if (!HasOption(arguments, "--disable-telemetry"))
            arguments.Add("--disable-telemetry");

        Process root;
        try
        {
            root = StartCore(corePath, directory, arguments);
        }
        catch (Exception error)
        {
            proxy.Stop();
            sink.Stop();
            Console.Error.WriteLine(
                "Unable to start OneZeroMiner: " +
                error.Message);
            return 2;
        }
        if (root == null)
        {
            proxy.Stop();
            sink.Stop();
            return 2;
        }

        Log("Started core PID " + root.Id +
            " with " + allowed.Count + " user pool endpoint(s)");
        root.WaitForExit();
        proxy.Stop();
        sink.Stop();
        return root.ExitCode;
    }
}
