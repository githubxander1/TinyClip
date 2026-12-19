using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TinyClip {
  // 端到端验证：读本地配置 -> 真实 Gitee Pull/Push -> 再 Pull 回来解密比对。不改历史文件。
  internal static class E2E {
    internal static int Main() {
      string dir="D:/Application/Data";
      var js=new JavaScriptSerializer();
      CloudConfig c;
      byte[] raw=File.ReadAllBytes(Path.Combine(dir,"cloud.dpapi"));
      byte[] clear=ProtectedData.Unprotect(raw,Encoding.UTF8.GetBytes("TinyClip.cloud.v1"),DataProtectionScope.CurrentUser);
      c=js.Deserialize<CloudConfig>(Encoding.UTF8.GetString(clear));
      c.Token="620fb85a554095220f635ae15332cf38";
      c.ParseRepoUrl();
      Console.WriteLine("目标: "+c.Owner+"/"+c.Repo+" 分支="+c.Branch+" 文件="+c.Path);

      CloudSync sync;
      try {
        sync=new CloudSync(dir);
        var prop=typeof(CloudSync).GetProperty("Config",BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public);
        if(prop==null||!prop.CanWrite){Console.WriteLine("E2E_FAIL Config 不可写");return 1;}
        prop.SetValue(sync,c,null);
      } catch(Exception ex) { Console.WriteLine("E2E_FAIL 构造失败: "+ex.Message); return 1; }

      try {
        Console.WriteLine("测试连接: "+sync.TestConnection());
        CloudPayload remote=sync.Pull();
        Console.WriteLine("云端现有: 条目="+remote.Items.Count+" 墓碑="+remote.Tombs.Count);

        var test=new CloudPayload{Device="E2E-VERIFY"};
        test.Items.AddRange(remote.Items);
        test.Tombs.AddRange(remote.Tombs);
        string tag="E2E_"+DateTime.Now.Ticks;
        test.Items.Add(new CloudItem{Id="e2e",Hash=tag,Kind="text",Text="端到端验证 "+DateTime.Now.ToString("HH:mm:ss"),Created=DateTime.UtcNow.ToString("o")});
        sync.Push(test);
        Console.WriteLine("Push: 成功");

        CloudPayload back=sync.Pull();
        bool found=back.Items.Any(i=>i.Hash==tag);
        Console.WriteLine("回读: 条目="+back.Items.Count+" 设备="+back.Device+" 找到测试条目="+(found?"是":"否"));
        Console.WriteLine(found?"E2E_OK 云端读写与加解密全部正常":"E2E_FAIL 回读未找到测试条目");
        return found?0:1;
      } catch(Exception ex) {
        Console.WriteLine("E2E_FAIL 异常: "+ex.Message);
        return 1;
      }
    }
  }
}
