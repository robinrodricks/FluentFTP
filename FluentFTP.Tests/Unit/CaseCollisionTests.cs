using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentFTP.Rules;
using Xunit;

namespace FluentFTP.Tests.Unit {
	/// <summary>
	/// Two files whose target paths differ only by case must not abort the whole batch (#1794)
	/// </summary>
	public class CaseCollisionTests : IDisposable {

		private class SyncTestClient : FtpClient {
			public List<FtpResult> FilesToUpload(string[] localFiles, Dictionary<string, bool> shouldExist) {
				return GetFilesToUpload2(localFiles, "/dir", new List<FtpRule>(), new List<FtpResult>(), shouldExist);
			}
		}

		private static readonly string[] RemotePaths = { "/dir/check.txt", "/dir/CHeck.txt" };

		private readonly string localDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

		public CaseCollisionTests() {
			// the files already exist locally, so that they are skipped without needing a server
			Directory.CreateDirectory(localDir);
			File.WriteAllText(Path.Combine(localDir, "check.txt"), "");
			File.WriteAllText(Path.Combine(localDir, "CHeck.txt"), "");
		}

		public void Dispose() {
			Directory.Delete(localDir, true);
		}

		[Fact]
		public void DownloadFiles() {
			using var client = new FtpClient();
			var results = client.DownloadFiles(localDir, RemotePaths, FtpLocalExists.Skip);
			AssertBothSkipped(results);
		}

		[Fact]
		public async Task DownloadFilesAsync() {
			using var client = new AsyncFtpClient();
			var results = await client.DownloadFiles(localDir, RemotePaths, FtpLocalExists.Skip);
			AssertBothSkipped(results);
		}

		[Fact]
		public void UploadFiles() {
			var first = Path.Combine(localDir, "check.txt");

			// a sub folder is used since both names are the same file on a case-insensitive file system
			var second = Path.Combine(Directory.CreateDirectory(Path.Combine(localDir, "sub")).FullName, "CHeck.txt");
			File.WriteAllText(second, "");

			using var client = new SyncTestClient();
			var shouldExist = new Dictionary<string, bool>();
			var toUpload = client.FilesToUpload(new[] { first, second }, shouldExist);

			Assert.Collection(toUpload,
				f => Assert.Equal("/dir/check.txt", f.RemotePath),
				f => Assert.Equal("/dir/CHeck.txt", f.RemotePath));
			Assert.True(shouldExist.ContainsKey("/dir/check.txt"));
		}

		private static void AssertBothSkipped(List<FtpResult> results) {
			Assert.Collection(results,
				f => Assert.Equal(RemotePaths[0], f.RemotePath),
				f => Assert.Equal(RemotePaths[1], f.RemotePath));
			Assert.All(results, f => Assert.True(f.IsSkipped));
		}
	}
}
