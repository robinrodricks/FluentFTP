using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace FluentFTP.Tests.Unit {
	public class ListingDataResetTests {

		private static readonly string[] Listing = {
			"-rw-r--r-- 1 owner group 10 Jan 01 2026 a.txt",
			"-rw-r--r-- 1 owner group 10 Jan 01 2026 b.txt",
			"-rw-r--r-- 1 owner group 10 Jan 01 2026 c.txt",
			"-rw-r--r-- 1 owner group 10 Jan 01 2026 d.txt",
		};

		/// <summary>
		/// Single-session FTP server that resets the data connection after 2 of 4 lines for the first
		/// <paramref name="resets"/> LIST commands, and replies 226 on the control connection every time.
		/// </summary>
		private static int StartServer(int resets) {
			var control = new TcpListener(IPAddress.Loopback, 0);
			control.Start();
			var port = ((IPEndPoint)control.LocalEndpoint).Port;
			_ = Task.Run(() => Serve(control, resets));
			return port;
		}

		private static void Serve(TcpListener control, int resets) {
			using var session = control.AcceptTcpClient();
			control.Stop();
			var stream = session.GetStream();
			var reader = new StreamReader(stream, Encoding.ASCII);
			void Reply(string text) => stream.Write(Encoding.ASCII.GetBytes(text + "\r\n"));
			TcpListener passive = null;

			Reply("220 ready");
			string command;
			while ((command = reader.ReadLine()) != null) {
				switch (command.Split(' ')[0].ToUpperInvariant()) {
					case "USER": Reply("331 password required"); break;
					case "PASS": Reply("230 logged in"); break;
					case "SYST": Reply("215 UNIX Type: L8"); break;
					case "PWD": Reply("257 \"/\" is the current directory"); break;
					case "TYPE": Reply("200 type set"); break;
					case "EPSV":
						passive = new TcpListener(IPAddress.Loopback, 0);
						passive.Start();
						Reply($"229 Entering Extended Passive Mode (|||{((IPEndPoint)passive.LocalEndpoint).Port}|)");
						break;
					case "LIST":
						using (var data = passive.AcceptSocket()) {
							passive.Stop();
							Reply("150 opening data connection");
							var reset = resets-- > 0;
							var lines = reset ? Listing.Take(2) : Listing;
							data.Send(Encoding.ASCII.GetBytes(string.Concat(lines.Select(l => l + "\r\n"))));
							if (reset) {
								// closing with a zero linger time sends RST instead of FIN
								data.LingerState = new LingerOption(true, 0);
							}
							else {
								data.Shutdown(SocketShutdown.Both);
							}
						}
						Reply("226 transfer complete");
						break;
					case "QUIT": Reply("221 bye"); return;
					default: Reply("502 not implemented"); break;
				}
			}
		}

		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		public void SyncReturnsCompleteListing(int resets) {
			using var client = new FtpClient("127.0.0.1", "user", "pass", StartServer(resets));
			client.Connect();

			Assert.Equal(4, client.GetListing("/").Length);
		}

		[Theory]
		[InlineData(0)]
		[InlineData(1)]
		public async Task AsyncReturnsCompleteListing(int resets) {
			await using var client = new AsyncFtpClient("127.0.0.1", "user", "pass", StartServer(resets));
			await client.Connect();

			Assert.Equal(4, (await client.GetListing("/")).Length);
		}

		[Fact]
		public void SyncThrowsWhenResetAgain() {
			using var client = new FtpClient("127.0.0.1", "user", "pass", StartServer(2));
			client.Connect();

			Assert.Throws<IOException>(() => client.GetListing("/"));
		}

		[Fact]
		public async Task AsyncThrowsWhenResetAgain() {
			await using var client = new AsyncFtpClient("127.0.0.1", "user", "pass", StartServer(2));
			await client.Connect();

			await Assert.ThrowsAsync<IOException>(() => client.GetListing("/"));
		}
	}
}
