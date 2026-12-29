using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace FluentFTP.Tests.Unit {
	public class UploadDirectoryMirrorTests : IDisposable {

		private readonly string localDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
		private readonly ConcurrentQueue<string> commands = new ConcurrentQueue<string>();

		public UploadDirectoryMirrorTests() {
			Directory.CreateDirectory(localDir);
			File.WriteAllText(Path.Combine(localDir, "a.txt"), "new");
		}

		public void Dispose() {
			Directory.Delete(localDir, true);
		}

		/// <summary>
		/// Single-session FTP server where every folder contains a.txt and extra.txt
		/// </summary>
		private int StartServer(string workingDir) {
			var control = new TcpListener(IPAddress.Loopback, 0);
			control.Start();
			var port = ((IPEndPoint)control.LocalEndpoint).Port;
			_ = Task.Run(() => Serve(control, workingDir));
			return port;
		}

		private void Serve(TcpListener control, string workingDir) {
			using var session = control.AcceptTcpClient();
			control.Stop();
			var stream = session.GetStream();
			var reader = new StreamReader(stream, Encoding.ASCII);
			void Reply(string text) => stream.Write(Encoding.ASCII.GetBytes(text + "\r\n"));
			TcpListener passive = null;
			var currentDir = workingDir;

			Reply("220 ready");
			string command;
			while ((command = reader.ReadLine()) != null) {
				commands.Enqueue(command);
				switch (command.Split(' ')[0].ToUpperInvariant()) {
					case "USER": Reply("331 password required"); break;
					case "PASS": Reply("230 logged in"); break;
					case "SYST": Reply("215 UNIX Type: L8"); break;
					case "PWD": Reply("257 \"" + currentDir + "\" is the current directory"); break;
					case "CWD":
						var dir = command.Substring(4);
						currentDir = dir.StartsWith("/") ? dir : currentDir.TrimEnd('/') + "/" + dir;
						Reply("250 directory changed");
						break;
					case "TYPE": Reply("200 type set"); break;
					case "DELE": Reply("250 deleted"); break;
					case "EPSV":
						passive = new TcpListener(IPAddress.Loopback, 0);
						passive.Start();
						Reply($"229 Entering Extended Passive Mode (|||{((IPEndPoint)passive.LocalEndpoint).Port}|)");
						break;
					case "LIST":
						using (var data = passive.AcceptSocket()) {
							passive.Stop();
							Reply("150 opening data connection");
							data.Send(Encoding.ASCII.GetBytes(
								"-rw-r--r-- 1 owner group 3 Jan 01 2026 a.txt\r\n" +
								"-rw-r--r-- 1 owner group 3 Jan 01 2026 extra.txt\r\n"));
							data.Shutdown(SocketShutdown.Both);
						}
						Reply("226 transfer complete");
						break;
					case "STOR":
						using (var data = passive.AcceptSocket()) {
							passive.Stop();
							Reply("150 opening data connection");
							var buffer = new byte[1024];
							while (data.Receive(buffer) > 0) { }
						}
						Reply("226 transfer complete");
						break;
					case "QUIT": Reply("221 bye"); return;
					default: Reply("502 not implemented"); break;
				}
			}
		}

		private void AssertMirrored(string absoluteDir, FtpRemoteExists existsMode) {
			// only the file that does not exist locally is deleted
			Assert.Equal(new[] { "DELE " + absoluteDir + "/extra.txt" }, commands.Where(c => c.StartsWith("DELE")));

			// the file that already exists on the server is detected
			Assert.Equal(existsMode == FtpRemoteExists.Skip ? 0 : 1, commands.Count(c => c.StartsWith("STOR")));
		}

		[Theory]
		[InlineData("/", "/site", "/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/", "site", "/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/", "site", "/site", FtpRemoteExists.Skip)]
		[InlineData("/home", "site", "/home/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/home", "site", "/home/site", FtpRemoteExists.Skip)]
		public void SyncDeletesOnlyExtraFiles(string workingDir, string remoteDir, string absoluteDir, FtpRemoteExists existsMode) {
			using var client = new FtpClient("127.0.0.1", "user", "pass", StartServer(workingDir));
			client.Connect();
			client.UploadDirectory(localDir, remoteDir, FtpFolderSyncMode.Mirror, existsMode);

			AssertMirrored(absoluteDir, existsMode);
		}

		[Theory]
		[InlineData("/", "/site", "/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/", "site", "/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/", "site", "/site", FtpRemoteExists.Skip)]
		[InlineData("/home", "site", "/home/site", FtpRemoteExists.OverwriteInPlace)]
		[InlineData("/home", "site", "/home/site", FtpRemoteExists.Skip)]
		public async Task AsyncDeletesOnlyExtraFiles(string workingDir, string remoteDir, string absoluteDir, FtpRemoteExists existsMode) {
			await using var client = new AsyncFtpClient("127.0.0.1", "user", "pass", StartServer(workingDir));
			await client.Connect();
			await client.UploadDirectory(localDir, remoteDir, FtpFolderSyncMode.Mirror, existsMode);

			AssertMirrored(absoluteDir, existsMode);
		}
	}
}
