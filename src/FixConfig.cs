using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TinyClip {
  // 修复旧配置：填入新令牌 + 正确的仓库解析 + 重置 SyncMedia=false
  internal static class FixConfig {
    internal static int Main() {
      string path="D:/Application/Data/cloud.dpapi";
      var js=new JavaScriptSerializer{MaxJsonLength=64*1024*1024,RecursionLimit=50};
      CloudConfig c;
      try {
        byte[] raw=File.ReadAllBytes(path);
        byte[] clear=ProtectedData.Unprotect(raw,Encoding.UTF8.GetBytes("TinyClip.cloud.v1"),DataProtectionScope.CurrentUser);
        c=js.Deserialize<CloudConfig>(Encoding.UTF8.GetString(clear));
      } catch(Exception ex){ Console.WriteLine("读取失败: "+ex.Message); return 1; }
      if(c==null)c=new CloudConfig();
      c.Token="620fb85a554095220f635ae15332cf38";
      c.RepoUrl="https://gitee.com/Xander_1/tinyclip-sync";
      c.ParseRepoUrl();
      c.SyncMedia=false;
      c.Branch=String.IsNullOrEmpty(c.Branch)?"master":c.Branch;
      c.Path=String.IsNullOrEmpty(c.Path)?"favorites.cloud":c.Path;
      Console.WriteLine("修正后: Owner="+c.Owner+" Repo="+c.Repo+" TokenLen="+c.Token.Length+" PassLen="+(c.Passphrase==null?0:c.Passphrase.Length)+" SyncMedia="+c.SyncMedia);
      byte[] outClear=Encoding.UTF8.GetBytes(js.Serialize(c));
      byte[] enc=ProtectedData.Protect(outClear,Encoding.UTF8.GetBytes("TinyClip.cloud.v1"),DataProtectionScope.CurrentUser);
      // 原子写 + .bak
      string tmp=path+".fix.tmp";
      try{
        File.WriteAllBytes(tmp,enc);
        if(File.Exists(path))File.Replace(tmp,path,path+".bak_fix",true);
        else File.Move(tmp,path);
      } finally { if(File.Exists(tmp))File.Delete(tmp); }
      Console.WriteLine("配置已写回");
      return 0;
    }
  }
}
