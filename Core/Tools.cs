using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
namespace DiskLens
{
    internal static class Tools
    {
        static string Resolve(string name, List<string> cmd)
        {
            if (name == "npm" || name == "pnpm" || name == "yarn")
            {
                string node = Runner.Find("node");
                if (node != null)
                {
                    string js = name == "npm" ? @"npm\bin\npm-cli.js" : name == "pnpm" ? @"pnpm\bin\pnpm.cjs" : @"yarn\bin\yarn.js";
                    foreach (string path in new[] { F.Dir(node), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + @"\npm" })
                    {
                        string full = F.Join(path, @"node_modules\" + js);
                        if (File.Exists(full))
                        {
                            cmd.Add(full);
                            return node;
                        }
                    }
                }
            }
            return Runner.Find(name);
        }
        public static bool Available(string name)
        {
            return Resolve(name, new List<string>()) != null;
        }
        public static string Invoke(string name, string[] args, string cwd, int ms, CancellationToken token)
        {
            var parts = new List<string>();
            var exe = Resolve(name, parts);
            if (string.IsNullOrEmpty(exe))
                throw new IOException(L.T("未安装工具 ", "Tool missing ") + name);
            parts.AddRange(args);
            int rc;
            string s = Runner.Run(exe, parts, cwd, ms, token, out rc);
            if (rc != 0)
                throw new IOException(name + " · " + rc + " " + (s.Length > 220 ? s.Substring(0, 220) : s));
            return s;
        }
        public static void Execute(Choice item, CancellationToken token)
        {
            Step step = item.action;
            string name = step.tool, target = step.target, cwd = Environment.SystemDirectory, check = "";
            string args = string.Join(" ", step.args);
            switch (name)
            {
                case "npm":
                    if (!args.StartsWith("cache clean --force --cache ") || !F.Eq(F.Join(step.args.Last(), "_cacache"), target))
                        throw new InvalidDataException();
                    break;
                case "uv":
                    if (!args.StartsWith("cache clean") && !args.StartsWith("cache prune"))
                        throw new InvalidDataException();
                    if (!F.Eq(step.args.Last(), target))
                        step.args = step.args.Concat(new[] { "--cache-dir", target }).ToArray();
                    break;
                case "pnpm":
                    check = Invoke("pnpm", new[] { "store", "path" }, cwd, 7000, token);
                    break;
                case "bun":
                    cwd = F.Join(Io.Base, "bun-project");
                    Directory.CreateDirectory(cwd);
                    if (!Win.Plain(cwd))
                        throw new InvalidDataException();
                    Io.Save(F.Join(cwd, "package.json"), new
                    {
                        name = "disklens-cache",
                        @private = true
                    });
                    check = Invoke("bun", new[] { "pm", "cache" }, cwd, 7000, token);
                    break;
                case "dotnet":
                    check = Invoke("dotnet", new[] { "nuget", "locals", "http-cache", "--list" }, cwd, 15000, token);
                    int split = check.LastIndexOf(": ", StringComparison.Ordinal);
                    if (split >= 0)
                        check = check.Substring(split + 2);
                    break;
                case "docker":
                    if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOCKER_HOST")) ||
                       !(args == "builder prune -f" || args == "image prune -f") ||
                       !Invoke("docker", new[] { "context", "inspect", "--format", "{{.Endpoints.docker.Host}}" }, cwd, 7000, token).StartsWith("npipe://"))
                        throw new IOException(L.T("不是本机 Docker 引擎。", "Not a local Docker engine."));
                    break;
                case "ollama":
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OLLAMA_HOST")) || !args.StartsWith("rm "))
                        throw new IOException("OLLAMA_HOST");
                    var running = Invoke("ollama", new[] { "ps" }, cwd, 7000, token);
                    if (running.Split('\n').Any(line => F.Eq(line.Trim().Split(' ')[0], step.args.Last())))
                        throw new IOException(L.T("模型正在运行。", "The model is in use."));
                    break;
                case "hf":
                    if (!args.StartsWith("cache rm ") || !step.args.Contains("--cache-dir"))
                        throw new InvalidDataException();
                    break;
                case "yarn":
                case "pip":
                    if (!F.Eq(step.args.Last(), target))
                        throw new InvalidDataException();
                    break;
                default:
                    throw new InvalidDataException();
            }
            if (name == "bun" || name == "pnpm" || name == "dotnet")
            {
                var p = Io.Full(check.Trim());
                if (!(F.Eq(target, p) || name == "pnpm" && F.Inside(p, target)) || !Win.Plain(p))
                    throw new IOException(L.T("工具报告的缓存路径已变化。", "Tool cache location changed."));
            }
            token.ThrowIfCancellationRequested();
            Invoke(name, step.args, cwd, 180000, token);
        }
    }
}
