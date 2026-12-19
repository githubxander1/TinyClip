using System;
using System.IO;
using System.Net;
using System.Text;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace TinyClip {
  // 诊断工具：解密本地云配置 + 测试 Gitee API 连通性（只读，不改数据）
  internal static class Diag {
    internal static int Main() {
      string dir = "D:/Application/Data";
      string cfg = Path.Combine(dir, "cloud.dpapi");
      if (!File.Exists(cfg)) { Console.WriteLine("NO_CONFIG"); return 1; }
      var js = new JavaScriptSerializer();
      CloudConfig c;
      try {
        byte[] raw = File.ReadAllBytes(cfg);
        byte[] clear = ProtectedData.Unprotect(raw, Encoding.UTF8.GetBytes("TinyClip.cloud.v1"), DataProtectionScope.CurrentUser);
        c = js.Deserialize<CloudConfig>(Encoding.UTF8.GetString(clear));
      } catch (Exception ex) { Console.WriteLine("DECRYPT_FAIL " + ex.Message); return 1; }
      Console.WriteLine("Owner=" + c.Owner);
      Console.WriteLine("Repo=" + c.Repo);
      Console.WriteLine("Branch=" + c.Branch);
      Console.WriteLine("Path=" + c.Path);
      Console.WriteLine("AutoSync=" + c.AutoSync);
      Console.WriteLine("TokenLen=" + (c.Token == null ? 0 : c.Token.Length));
      Console.WriteLine("PassLen=" + (c.Passphrase == null ? 0 : c.Passphrase.Length));

      // 测试 Gitee contents API（GET，只读）
      string url = "https://gitee.com/api/v5/repos/" + Uri.EscapeDataString(c.Owner) + "/" + Uri.EscapeDataString(c.Repo)
        + "/contents/" + c.Path + "?access_token=" + Uri.EscapeDataString(c.Token) + "&ref=" + Uri.EscapeDataString(c.Branch);
      try {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "GET"; req.Timeout = 15000; req.UserAgent = "TinyClip/0.2"; req.Accept = "application/json";
        using (var resp = (HttpWebResponse)req.GetResponse())
        using (var sr = new StreamReader(resp.GetResponseStream()))
          Console.WriteLine("API_GET=OK status=" + (int)resp.StatusCode + " body=" + sr.ReadToEnd().Substring(0, Math.Min(300, sr.ReadToEnd().Length)));
      } catch (WebException ex) {
        var resp = ex.Response as HttpWebResponse;
        Console.WriteLine("API_GET=FAIL status=" + (resp == null ? "null" : ((int)resp.StatusCode).ToString()) + " msg=" + ex.Message);
        if (resp != null) using (var sr = new StreamReader(resp.GetResponseStream())) Console.WriteLine("  body=" + sr.ReadToEnd());
      } catch (Exception ex) { Console.WriteLine("API_GET=ERR " + ex.Message); }
      return 0;
    }
  }
}
