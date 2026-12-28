using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using SidsPS5.Core;
using SidsPS5.Views;

namespace SidsPS5.Tests
{
    class Ps5ViewTests
    {
        public void ProfilesAreIndependentAndCanBeForgotten()
        {
            var session = new Session(Program.TempFolder);
            var target = new ConsoleProfile { Ps5Ip = "127.0.0.1", Ps5FtpPort = 2333, Ps5User = "a", Ps5Firmware = "12.00" };
            session.SaveProfile("Sala", target);
            target.Ps5Ip = "127.0.0.2";
            session.SaveProfile("Quarto", target);
            Check.Fails("existe", () => session.SaveProfile("sala", target));
            session = new Session(Program.TempFolder);
            var profiles = session.Store.Config.Profiles;
            Check.Equal("127.0.0.1", profiles[0].Ps5Ip);
            Check.Equal("12.00", profiles[0].Ps5Firmware);
            Check.Equal(2333, profiles[0].Ps5FtpPort);
            Check.Equal("", session.Host);
            session.ForgetProfile(profiles[0]);
            Check.Equal("Quarto", new Store(Program.TempFolder).Config.Profiles[0].Name);
        }

        public void OnlyFullIpv4AddressesAreAccepted()
        {
            foreach (var good in new[] { "192.168.1.50", "10.0.0.1" }) Check.True(Ps5View.IsIpv4(good), good);
            foreach (var bad in new[] { "", "1", "192.168.1", "192.168.1.256", "192.168.1.50.", "192.168.001.050", "192.168.1.50:2121", "::1", "ps5.local" })
                Check.True(!Ps5View.IsIpv4(bad), "recusar «" + bad + "»");
        }

        public void FailedConnectionKeepsThePreviousConsole()
        {
            var session = new Session(Program.TempFolder);
            session.Store.UpdateConfig(c => { c.Ps5Ip = "192.168.99.9"; c.Ps5FtpPort = 1337; c.Ps5User = "eu"; c.Ps5Pass = "segredo"; c.Ps5Firmware = "12.00"; });
            session.StartDemo();
            Check.Fails("FTP", () => Ps5View.SwitchTo(session, new Config { Ps5Ip = "127.0.0.1", Ps5FtpPort = ClosedPort() }, (_, __) => { }));
            var saved = new Session(session.Store.Folder).Store.Config;
            Check.Equal("192.168.99.9|1337|eu|segredo|12.00", $"{saved.Ps5Ip}|{saved.Ps5FtpPort}|{saved.Ps5User}|{saved.Ps5Pass}|{saved.Ps5Firmware}");
            Check.True(!session.Demo, "sai da demonstração");
        }

        public void ConnectionIsSavedAndLeavesTheDemo()
        {
            using (var ps5 = new FakePs5(Path.Combine(Program.TempFolder, "ps5")))
            {
                ps5.Put("/data/nexHEN/config.ini", "FTP=1");
                ps5.Put("/user/appmeta/PPSA00001/param.json", "{\"titleName\":\"Jogo\",\"contentVersion\":\"01.000\"}");
                var session = new Session(Path.Combine(Program.TempFolder, "dados"));
                session.StartDemo();
                Ps5View.SwitchTo(session, new Config { Ps5Ip = "127.0.0.1", Ps5FtpPort = ps5.FtpPort }, (_, __) => { });
                session.Refresh();
                Check.True(!session.Demo && session.Overview.Scan.Nexhen.Present, "mostra a consola a sério");
                Check.Equal("Jogo", session.Overview.Scan.Apps[0].Name);
                Check.Equal($"127.0.0.1:{ps5.FtpPort}", $"{session.Store.Config.Ps5Ip}:{session.Store.Config.Ps5FtpPort}");

                session.Store.UpdateConfig(c => c.Ps5Firmware = "12.00");
                Ps5View.SwitchTo(session, new Config { Ps5Ip = "127.0.0.1", Ps5FtpPort = ps5.FtpPort }, (_, __) => { });
                Check.Equal("12.00", session.Store.Config.Ps5Firmware, "a consola é a mesma: o firmware indicado à mão fica;");
            }
        }

        /// <summary>Logo a seguir ao jailbreak, a consola nova ainda não tem FTP: fica a ligação, sem nada do que era da anterior.</summary>
        public void ANewConsoleWithoutFtpInheritsNothing()
        {
            FakeListener elfldr;
            try { elfldr = new FakeListener(Ports.Elfldr); }
            catch (SocketException) { Console.WriteLine($"       (porta {Ports.Elfldr} ocupada neste PC: teste saltado)"); return; }
            using (elfldr)
            {
                var session = new Session(Program.TempFolder);
                session.Store.UpdateConfig(c => { c.Ps5Ip = "192.168.99.9"; c.Ps5Firmware = "12.00"; });
                session.Store.SaveScan(new Scan { Host = "192.168.99.9" });
                Check.Fails("ainda não tem FTP", () => Ps5View.SwitchTo(session, new Config { Ps5Ip = "127.0.0.1", Ps5FtpPort = ClosedPort() }, (_, __) => { }));
                var saved = new Store(session.Store.Folder);
                Check.Equal("127.0.0.1", saved.Config.Ps5Ip, "consola nova;");
                Check.Equal("", saved.Config.Ps5Firmware, "firmware da outra consola;");
                Check.Equal(null, saved.LastScan, "análise da outra consola;");
            }
        }

        static int ClosedPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
