using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
namespace DiskLens
{
    internal static class Updater
    {
        const string API = "https://api.github.com/repos/madoka-chann/DiskLens/releases/latest";
        const string Repo = "https://github.com/madoka-chann/DiskLens/releases/download/";
        static readonly string[] Files = { "DiskLens.exe", "smd.exe" };
        public sealed class Asset
        {
            public string name
            {
                get; set;
            }
            public string digest
            {
                get; set;
            }
            public string browser_download_url
            {
                get; set;
            }
            public long size
            {
                get; set;
            }
        }
        public sealed class Release
        {
            public string tag_name
            {
                get; set;
            }
            public bool draft
            {
                get; set;
            }
            public bool prerelease
            {
                get; set;
            }
            public List<Asset> assets
            {
                get; set;
            }
        }
        static Release latest;
        static readonly HttpClient client = Client();
        static HttpClient Client()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(4), MaxResponseContentBufferSize = 256 * 1024 * 1024 };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DiskLens/" + typeof(Updater).Assembly.GetName().Version);
            return http;
        }
        public static string Check()
        {
            using var response = client.GetAsync(API).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            latest = Io.Parse<Release>(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            if (latest == null || latest.draft || latest.prerelease || !Regex.IsMatch(latest.tag_name ?? "", "^v[0-9]+[.][0-9]+[.][0-9]+$"))
                return null;
            Version remote = Version.Parse(latest.tag_name.Substring(1) + ".0");
            return remote > Assembly.GetExecutingAssembly().GetName().Version ? latest.tag_name : null;
        }
        internal static void Validate(byte[] file, Asset a, string version, string name)
        {
            if (!Files.Contains(name) || a == null || a.name != name || a.browser_download_url != Repo + version + "/" + name || a.size < 1 || a.size > 268435456 || file.LongLength != a.size)
                throw new InvalidDataException("Unexpected release asset");
            using (var sha = SHA256.Create())
            {
                string hash = "sha256:" + BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                if (a.digest != hash)
                    throw new InvalidDataException("SHA-256");
            }
        }
        static Asset AssetFor(string version, string name)
        {
            if (latest == null || latest.tag_name != version)
                throw new InvalidDataException();
            var asset = latest.assets.Single(x => x.name == name);
            if (asset.browser_download_url != Repo + version + "/" + name || asset.size <= 0 || asset.size > 268435456)
                throw new InvalidDataException();
            return asset;
        }
        public static string Fetch(string version)
        {
            var folder = F.Join(Io.Base, @"updates\" + version);
            foreach (string name in Files)
            {
                var a = AssetFor(version, name);
                {
                    byte[] buffer = client.GetByteArrayAsync(a.browser_download_url).GetAwaiter().GetResult();
                    Validate(buffer, a, version, name);
                    Io.Atomic(F.Join(folder, name), s => s.Write(buffer, 0, buffer.Length));
                }
            }
            return version;
        }
        public static void Apply(string version)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (!Win.Plain(dir) || !F.Eq(F.Leaf(Environment.ProcessPath), "DiskLens.exe"))
                throw new InvalidDataException();
            var pairs = new Dictionary<string, string>();
            var old = new Dictionary<string, string>();
            string suffix = "." + Guid.NewGuid().ToString("N");
            foreach (var name in Files)
            {
                string source = F.Join(Io.Base, @"updates\" + version + @"\" + name), target = F.Join(dir, name);
                var a = AssetFor(version, name);
                byte[] data = File.ReadAllBytes(source);
                Validate(data, a, version, name);
                if (!Win.Plain(F.Dir(source)) || !File.Exists(target) || (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException();
                string next = target + suffix + ".new";
                using (var file = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(data, 0, data.Length);
                var id = FileVersionInfo.GetVersionInfo(next);
                if (id.FileVersion != version.Substring(1) + ".0" || !F.Eq(id.CompanyName, "madoka-chann") ||
                    !F.Eq(Path.GetFileNameWithoutExtension(id.OriginalFilename), Path.GetFileNameWithoutExtension(name)))
                    throw new InvalidDataException("Package identity");
                pairs.Add(target, next);
            }
            try
            {
                foreach (var pair in pairs)
                {
                    string backup = pair.Key + suffix + ".bak";
                    File.Move(pair.Key, backup);
                    old.Add(pair.Key, backup);
                    File.Move(pair.Value, pair.Key);
                }
                Process.Start(new ProcessStartInfo(F.Join(dir, Files[0])) { UseShellExecute = false, WorkingDirectory = dir });
            }
            catch
            {
                foreach (var p in old.Reverse())
                    if (File.Exists(p.Value))
                    {
                        if (File.Exists(p.Key))
                            File.Move(p.Key, p.Key + suffix + ".failed");
                        File.Move(p.Value, p.Key);
                    }
                throw;
            }
        }
    }
}
