using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TinyClip {
  // 云同步配置：本机 DPAPI 加密保存（token 与口令绝不落明文）
  public sealed class CloudConfig {
    public string RepoUrl { get; set; }        // 完整仓库地址，用户只需粘贴这一个
    public string Owner { get; set; }          // 由 RepoUrl 自动解析
    public string Repo { get; set; }           // 由 RepoUrl 自动解析
    public string Branch { get; set; }
    public string Path { get; set; }
    public string Token { get; set; }
    public string Passphrase { get; set; }
    public bool AutoSync { get; set; }
    public bool SyncMedia { get; set; }        // 是否同步图片/文件（默认关）
    public CloudConfig() { Branch = "master"; Path = "favorites.cloud"; AutoSync = true; SyncMedia = false; }
    public bool Ready {
      get {
        return !String.IsNullOrWhiteSpace(Owner) && !String.IsNullOrWhiteSpace(Repo)
          && !String.IsNullOrWhiteSpace(Token) && !String.IsNullOrWhiteSpace(Passphrase);
      }
    }
    // 从完整 Gitee 仓库地址解析 owner/repo；兼容旧格式（Repo 里是完整 URL）
    public bool ParseRepoUrl() {
      string url = RepoUrl;
      if (String.IsNullOrWhiteSpace(url)) {
        if (!String.IsNullOrWhiteSpace(Repo) && Repo.IndexOf("://") >= 0) url = Repo;  // 旧配置兼容
        else if (!String.IsNullOrWhiteSpace(Owner) && !String.IsNullOrWhiteSpace(Repo)) return true;
      }
      if (String.IsNullOrWhiteSpace(url)) return false;
      string s = url.Trim().TrimEnd('/');
      if (s.StartsWith("git@", StringComparison.OrdinalIgnoreCase)) s = s.Substring(s.IndexOf(':') + 1);  // -> owner/repo
      else { int scheme = s.IndexOf("://"); if (scheme >= 0) s = s.Substring(scheme + 3); }               // -> host/owner/repo
      s = s.Replace(".git", "");
      string[] parts = s.Split(new[] { '/', ':' }, StringSplitOptions.RemoveEmptyEntries);
      if (parts.Length < 2) return false;
      Owner = parts[parts.Length - 2];
      Repo = parts[parts.Length - 1];
      RepoUrl = "https://gitee.com/" + Owner + "/" + Repo;
      return true;
    }
  }

  // 云端条目：文本字段 + 可选图片/文件（受 SyncMedia 控制）
  public sealed class CloudItem {
    public string Id { get; set; }
    public string Hash { get; set; }
    public string Kind { get; set; }       // text / image / files（空视为 text）
    public string Text { get; set; }
    public string Html { get; set; }
    public string Rtf { get; set; }
    public string[] Files { get; set; }    // 文件路径（Kind=files）
    public string ImageData { get; set; }  // base64 图片（Kind=image）
    public string Created { get; set; }
    public bool Pinned { get; set; }
    public string EffectiveKind { get { return String.IsNullOrEmpty(Kind) ? "text" : Kind; } }
  }

  // 墓碑：一条"此条已删除"的留言，阻止删除项被并集合并复活
  public sealed class CloudTomb {
    public string Hash { get; set; }
    public string Time { get; set; }
  }

  public sealed class CloudPayload {
    public int Version { get; set; }
    public string Device { get; set; }
    public List<CloudItem> Items { get; set; }
    public List<CloudTomb> Tombs { get; set; }
    public CloudPayload() { Version = 2; Items = new List<CloudItem>(); Tombs = new List<CloudTomb>(); }
  }

  // Gitee 私有仓库 + 口令加密 + 墓碑删除的收藏同步
  public sealed class CloudSync {
    private readonly string configPath;
    private readonly string tombPath;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("TinyClip.cloud.v1");
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("TCLOUD01");
    private static readonly JavaScriptSerializer JS = Storage.Serializer();
    private const int TombLimit = 2000;

    public CloudConfig Config { get; private set; }

    public CloudSync(string dir) {
      string full = Path.GetFullPath(dir);
      configPath = Path.Combine(full, "cloud.dpapi");
      tombPath = Path.Combine(full, "cloud_tombs.dpapi");
      Config = ReadConfig();
      if (Config.Ready) Config.ParseRepoUrl();  // 自动修正旧配置里 URL 填错的问题
    }

    public CloudConfig ReadConfig() {
      try {
        if (File.Exists(configPath)) {
          byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(configPath), Entropy, DataProtectionScope.CurrentUser);
          try { return JS.Deserialize<CloudConfig>(Encoding.UTF8.GetString(clear)) ?? new CloudConfig(); }
          finally { Array.Clear(clear, 0, clear.Length); }
        }
      } catch { }
      return new CloudConfig();
    }

    public void SaveConfig(CloudConfig value) {
      Config = value;
      Directory.CreateDirectory(Path.GetDirectoryName(configPath));
      byte[] clear = Encoding.UTF8.GetBytes(JS.Serialize(value));
      try { Storage.AtomicWrite(configPath, ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser)); }
      finally { Array.Clear(clear, 0, clear.Length); }
    }

    public string Describe() { return Config.Ready ? (Config.Owner + "/" + Config.Repo + " · " + Config.Path) : "未配置"; }

    // 从 Gitee JSON 里取一个字符串字段（避免 JavaScriptSerializer 不支持 Dictionary<string,object>）
    private static string JsonString(string json, string key) {
      if (String.IsNullOrEmpty(json)) return null;
      string needle = "\"" + key + "\"";
      int i = json.IndexOf(needle, StringComparison.Ordinal);
      if (i < 0) return null;
      i = json.IndexOf(':', i + needle.Length);
      if (i < 0) return null;
      i++;
      while (i < json.Length && Char.IsWhiteSpace(json[i])) i++;
      if (i >= json.Length || json[i] != '"') return null;
      i++;
      int start = i;
      while (i < json.Length && json[i] != '"') { if (json[i] == '\\' && i + 1 < json.Length) i++; i++; }
      return json.Substring(start, Math.Min(i, json.Length) - start);
    }

    // 测试连接：真实调用 Gitee API 验证令牌+仓库+权限，返回可读结果
    public string TestConnection() {
      if (!Config.Ready) return "未配置完整";
      string url = BaseUrl() + "?access_token=" + Uri.EscapeDataString(Config.Token) + "&ref=" + Uri.EscapeDataString(Config.Branch);
      try {
        string raw = Http(url, "GET", null);
        string sha = JsonString(raw, "sha");
        if (!String.IsNullOrEmpty(sha)) return "连接成功 ✓ 云端已有数据（sha=" + sha.Substring(0, Math.Min(8, sha.Length)) + "…）";
        return "连接成功 ✓ 云端为空，首次同步会创建";
      } catch (WebException ex) {
        HttpWebResponse resp = ex.Response as HttpWebResponse;
        if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return "连接成功 ✓ 云端暂无文件，首次同步会创建";
        if (resp != null && resp.StatusCode == HttpStatusCode.Unauthorized) return "失败：令牌无效或无权限（401）";
        if (resp != null && resp.StatusCode == HttpStatusCode.Forbidden) return "失败：令牌缺少 projects 权限（403）";
        return "失败：" + ex.Message;
      } catch (Exception ex) { return "失败：" + ex.Message; }
    }

    // 本地墓碑（DPAPI 加密）
    public List<CloudTomb> LoadTombs() {
      try {
        if (File.Exists(tombPath)) {
          byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(tombPath), Entropy, DataProtectionScope.CurrentUser);
          try {
            List<CloudTomb> list = JS.Deserialize<List<CloudTomb>>(Encoding.UTF8.GetString(clear));
            return list ?? new List<CloudTomb>();
          } finally { Array.Clear(clear, 0, clear.Length); }
        }
      } catch { }
      return new List<CloudTomb>();
    }

    public void SaveTombs(List<CloudTomb> tombs) {
      Directory.CreateDirectory(Path.GetDirectoryName(tombPath));
      byte[] clear = Encoding.UTF8.GetBytes(JS.Serialize(tombs));
      try { Storage.AtomicWrite(tombPath, ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser)); }
      finally { Array.Clear(clear, 0, clear.Length); }
    }

    // 合并墓碑：按 hash 去重，上限截断（按时间保留最新）
    public static List<CloudTomb> MergeTombs(IEnumerable<CloudTomb> a, IEnumerable<CloudTomb> b) {
      Dictionary<string, CloudTomb> map = new Dictionary<string, CloudTomb>(StringComparer.Ordinal);
      foreach (CloudTomb t in (a ?? new List<CloudTomb>()).Concat(b ?? new List<CloudTomb>())) {
        if (t == null || String.IsNullOrEmpty(t.Hash)) continue;
        CloudTomb old;
        if (!map.TryGetValue(t.Hash, out old) || String.CompareOrdinal(t.Time, old.Time) > 0) map[t.Hash] = t;
      }
      return map.Values.OrderByDescending(t => t.Time).Take(TombLimit).ToList();
    }

    // 拉取云端整包；文件不存在返回空包
    public CloudPayload Pull() {
      if (!Config.Ready) throw new InvalidOperationException("云同步未配置");
      string url = BaseUrl() + "?access_token=" + Uri.EscapeDataString(Config.Token) + "&ref=" + Uri.EscapeDataString(Config.Branch);
      string content;
      try { content = Http(url, "GET", null); }
      catch (WebException ex) {
        HttpWebResponse resp = ex.Response as HttpWebResponse;
        if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return new CloudPayload();
        throw;
      }
      string trimmed = content == null ? "" : content.Trim();
      if (trimmed.Length == 0 || trimmed == "[]" || trimmed.StartsWith("[")) return new CloudPayload();  // Gitee 空文件返回 []
      // Gitee contents API 返回 JSON 对象，base64 内容在 "content" 字段里
      string b64 = trimmed.StartsWith("{") ? JsonString(trimmed, "content") : trimmed;
      if (String.IsNullOrEmpty(b64)) {
        string msg = JsonString(trimmed, "message");
        if (msg != null && msg.IndexOf("404") >= 0) return new CloudPayload();
        return new CloudPayload();
      }
      byte[] blob = null;
      try { blob = Convert.FromBase64String(b64.Replace("\r", "").Replace("\n", "")); } catch { }
      int head = Magic.Length + 1 + 16 + 16;
      // 云端文件结构性损坏（被截断/覆盖/HTML 错误页）：留底到本地 favorites.cloud.broken，返回空包，本次同步用本地收藏重建云端
      if (trimmed.StartsWith("<") || blob == null || blob.Length < head || (blob.Length - head) % 16 != 0
        || !Magic.SequenceEqual(blob.Take(Magic.Length)) || blob[Magic.Length] != 1) {
        try { Storage.AtomicWrite(configPath + ".broken", Encoding.UTF8.GetBytes(b64 ?? "")); } catch { }
        return new CloudPayload();
      }
      try { return Decrypt(blob, Config.Passphrase); }
      catch (CryptographicException) { throw new InvalidDataException("加密口令不对：两台机器要填同一个口令"); }
      catch { try { Storage.AtomicWrite(configPath + ".broken", Encoding.UTF8.GetBytes(b64 ?? "")); } catch { } return new CloudPayload(); }
    }

    // 推送整包（sha 存在则更新，否则新建）
    public void Push(CloudPayload payload) {
      if (!Config.Ready) throw new InvalidOperationException("云同步未配置");
      byte[] blob = Encrypt(payload, Config.Passphrase);
      string b64 = Convert.ToBase64String(blob);
      string url = BaseUrl();
      string sha = null;
      try {
        string raw = Http(url + "?access_token=" + Uri.EscapeDataString(Config.Token) + "&ref=" + Uri.EscapeDataString(Config.Branch), "GET", null);
        sha = JsonString(raw, "sha");
      } catch (WebException ex) {
        HttpWebResponse resp = ex.Response as HttpWebResponse;
        if (resp == null || resp.StatusCode != HttpStatusCode.NotFound) throw;
      }
      string body = "access_token=" + Uri.EscapeDataString(Config.Token)
        + "&content=" + Uri.EscapeDataString(b64)
        + "&message=" + Uri.EscapeDataString("TinyClip sync " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"))
        + "&branch=" + Uri.EscapeDataString(Config.Branch);
      if (!String.IsNullOrEmpty(sha)) body += "&sha=" + Uri.EscapeDataString(sha);
      Http(url, sha == null ? "POST" : "PUT", body);
    }

    private string BaseUrl() {
      return "https://gitee.com/api/v5/repos/" + Uri.EscapeDataString(Config.Owner) + "/"
        + Uri.EscapeDataString(Config.Repo) + "/contents/" + Config.Path;
    }

    private static string Http(string url, string method, string body) {
      ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
      HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
      req.Method = method; req.Timeout = 20000; req.ReadWriteTimeout = 20000;
      req.UserAgent = "TinyClip/0.2"; req.Accept = "application/json";
      if (body != null) {
        req.ContentType = "application/x-www-form-urlencoded;charset=utf-8";
        byte[] data = Encoding.UTF8.GetBytes(body);
        req.ContentLength = data.Length;
        using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
      }
      using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
      using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
        return r.ReadToEnd();
    }

    // gzip(JSON) -> AES-256-CBC -> [magic(8)][ver(1)][salt(16)][iv(16)][cipher]
    private static byte[] Encrypt(CloudPayload payload, string passphrase) {
      byte[] plain = Encoding.UTF8.GetBytes(JS.Serialize(payload));
      byte[] compressed;
      using (MemoryStream ms = new MemoryStream()) {
        using (GZipStream gz = new GZipStream(ms, CompressionMode.Compress, true)) gz.Write(plain, 0, plain.Length);
        compressed = ms.ToArray();
      }
      byte[] salt = new byte[16], iv = new byte[16];
      using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) { rng.GetBytes(salt); rng.GetBytes(iv); }
      byte[] key = new Rfc2898DeriveBytes(passphrase, salt, 100000).GetBytes(32);
      byte[] cipher;
      using (Aes aes = Aes.Create()) {
        aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        using (ICryptoTransform enc = aes.CreateEncryptor()) cipher = enc.TransformFinalBlock(compressed, 0, compressed.Length);
      }
      byte[] result = new byte[Magic.Length + 1 + salt.Length + iv.Length + cipher.Length];
      int p = 0;
      Buffer.BlockCopy(Magic, 0, result, p, Magic.Length); p += Magic.Length;
      result[p++] = 1;
      Buffer.BlockCopy(salt, 0, result, p, salt.Length); p += salt.Length;
      Buffer.BlockCopy(iv, 0, result, p, iv.Length); p += iv.Length;
      Buffer.BlockCopy(cipher, 0, result, p, cipher.Length);
      Array.Clear(plain, 0, plain.Length); Array.Clear(compressed, 0, compressed.Length); Array.Clear(key, 0, key.Length);
      return result;
    }

    private static CloudPayload Decrypt(byte[] blob, string passphrase) {
      int head = Magic.Length + 1;
      if (blob.Length < head + 32 || !Magic.SequenceEqual(blob.Take(Magic.Length))) throw new InvalidDataException("不是轻剪贴云文件");
      if (blob[Magic.Length] != 1) throw new InvalidDataException("云文件版本不受支持");
      byte[] salt = blob.Skip(head).Take(16).ToArray();
      byte[] iv = blob.Skip(head + 16).Take(16).ToArray();
      byte[] cipher = blob.Skip(head + 32).ToArray();
      byte[] key = new Rfc2898DeriveBytes(passphrase, salt, 100000).GetBytes(32);
      byte[] compressed;
      using (Aes aes = Aes.Create()) {
        aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        using (ICryptoTransform dec = aes.CreateDecryptor()) compressed = dec.TransformFinalBlock(cipher, 0, cipher.Length);
      }
      byte[] plain;
      using (MemoryStream input = new MemoryStream(compressed))
      using (GZipStream gz = new GZipStream(input, CompressionMode.Decompress))
      using (MemoryStream output = new MemoryStream()) { gz.CopyTo(output); plain = output.ToArray(); }
      try {
        CloudPayload payload = JS.Deserialize<CloudPayload>(Encoding.UTF8.GetString(plain));
        if (payload == null) throw new InvalidDataException("云端收藏格式错误");
        if (payload.Items == null) payload.Items = new List<CloudItem>();
        if (payload.Tombs == null) payload.Tombs = new List<CloudTomb>();
        return payload;
      } finally { Array.Clear(plain, 0, plain.Length); Array.Clear(compressed, 0, compressed.Length); Array.Clear(key, 0, key.Length); }
    }
  }
}
