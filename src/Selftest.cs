using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace TinyClip {
  // 离线自测：验证加密往返 / gzip / 墓碑合并 / 序列化。仅编译进测试 exe。
  internal static class Selftest {
    [STAThread]internal static int Main(){return Run();}
    internal static int Run() {
      int pass = 0, fail = 0;
      Action<string,bool> check = (name, ok) => { Console.WriteLine((ok?"[OK]   ":"[FAIL] ")+name); if(ok)pass++;else fail++; };

      // 1. 加密往返：构造 payload -> 加密 -> 解密 -> 比对
      var payload = new CloudPayload();
      payload.Items.Add(new CloudItem{Id="a1",Hash="ABC123",Text="测试文本\n第二行 <>& 中文",Html="",Rtf="",Created=DateTime.UtcNow.ToString("o"),Pinned=true});
      payload.Items.Add(new CloudItem{Id="a2",Hash="DEF456",Text="另一条",Created=DateTime.UtcNow.ToString("o")});
      payload.Tombs.Add(new CloudTomb{Hash="OLD1",Time=DateTime.UtcNow.ToString("o")});
      payload.Device="TEST-PC";

      byte[] blob = CryptTest.Encrypt(payload, "pass1234");
      check("加密输出非空", blob != null && blob.Length > 0);
      check("magic 头正确", Encoding.ASCII.GetString(blob,0,8)=="TCLOUD01");
      CloudPayload back = CryptTest.Decrypt(blob, "pass1234");
      check("往返-条目数", back.Items.Count==2);
      check("往返-文本内容", back.Items[0].Text==payload.Items[0].Text);
      check("往返-中文与换行", back.Items[0].Text.Contains("中文")&&back.Items[0].Text.Contains("\n"));
      check("往返-墓碑", back.Tombs.Count==1&&back.Tombs[0].Hash=="OLD1");
      check("往返-设备名", back.Device=="TEST-PC");
      check("往返-Pinned", back.Items[0].Pinned==true);

      // 2. 错误口令应抛出
      bool threw=false; try{ CryptTest.Decrypt(blob,"wrongpass"); }catch{ threw=true; }
      check("错误口令被拒绝", threw);

      // 3. 每次加密 salt/iv 随机 -> 同明文不同密文
      byte[] blob2 = CryptTest.Encrypt(payload,"pass1234");
      check("同明文密文不同(随机IV)", !blob.SequenceEqual(blob2));

      // 4. 压缩确实生效（大文本密文远小于明文）
      var big = new CloudPayload();
      big.Items.Add(new CloudItem{Hash="BIG",Text=new string('x',200000)});
      byte[] bigBlob = CryptTest.Encrypt(big,"pass1234");
      check("gzip压缩生效", bigBlob.Length < 5000);

      // 5. 墓碑合并去重 + 取最新
      var a=new List<CloudTomb>{new CloudTomb{Hash="H1",Time="2026-01-01T00:00:00Z"},new CloudTomb{Hash="H2",Time="2026-01-01T00:00:00Z"}};
      var b=new List<CloudTomb>{new CloudTomb{Hash="H1",Time="2026-06-01T00:00:00Z"},new CloudTomb{Hash="H3",Time="2026-03-01T00:00:00Z"}};
      var merged=CloudSync.MergeTombs(a,b);
      check("墓碑合并-去重", merged.Count==3);
      check("墓碑合并-取最新时间", merged.First(t=>t.Hash=="H1").Time=="2026-06-01T00:00:00Z");

      // 6. 序列化后 hash 字段保留（合并依赖 hash）
      string json=Storage.Serializer().Serialize(payload);
      check("序列化含hash字段", json.Contains("ABC123"));

      // 7. 仓库 URL 解析（新格式 + 旧格式兼容）
      var c1=new CloudConfig{RepoUrl="https://gitee.com/Xander_1/tinyclip-sync"};
      c1.ParseRepoUrl();
      check("URL解析-owner", c1.Owner=="Xander_1");
      check("URL解析-repo", c1.Repo=="tinyclip-sync");
      var c2=new CloudConfig{Repo="https://gitee.com/foo/bar.git"};  // 旧配置填错成URL
      c2.ParseRepoUrl();
      check("URL解析-旧格式兼容", c2.Owner=="foo"&&c2.Repo=="bar");
      var c3=new CloudConfig{RepoUrl="git@gitee.com:abc/xyz.git"};
      c3.ParseRepoUrl();
      check("URL解析-SSH格式", c3.Owner=="abc"&&c3.Repo=="xyz");
      check("SyncMedia默认关闭", new CloudConfig().SyncMedia==false);

      // 8. 图片/文件字段加密往返
      var media=new CloudPayload();
      media.Items.Add(new CloudItem{Id="img1",Hash="IMG1",Kind="image",ImageData=Convert.ToBase64String(new byte[]{1,2,3,4,5}),Created=DateTime.UtcNow.ToString("o")});
      media.Items.Add(new CloudItem{Id="f1",Hash="FIL1",Kind="files",Files=new[]{"C:/a.txt","C:/b.pdf"},Created=DateTime.UtcNow.ToString("o")});
      CloudPayload mediaBack=CryptTest.Decrypt(CryptTest.Encrypt(media,"pass1234"),"pass1234");
      check("图片字段往返", mediaBack.Items[0].Kind=="image"&&mediaBack.Items[0].ImageData==media.Items[0].ImageData);
      check("文件字段往返", mediaBack.Items[1].Kind=="files"&&mediaBack.Items[1].Files.Length==2&&mediaBack.Items[1].Files[1]=="C:/b.pdf");
      check("旧条目Kind空视为text", new CloudItem{Text="x"}.EffectiveKind=="text");

      Console.WriteLine("\n结果: "+pass+" 通过, "+fail+" 失败");
      return fail==0?0:1;
    }
  }

  // 把 CloudSync 的私有加密方法镜像出来供自测（保持算法一致）
  internal static class CryptTest {
    private static readonly byte[] Magic=Encoding.ASCII.GetBytes("TCLOUD01");
    private static readonly JavaScriptSerializer JS=Storage.Serializer();
    internal static byte[] Encrypt(CloudPayload payload,string passphrase){
      byte[] plain=Encoding.UTF8.GetBytes(JS.Serialize(payload));
      byte[] compressed;using(MemoryStream ms=new MemoryStream()){using(GZipStream gz=new GZipStream(ms,CompressionMode.Compress,true))gz.Write(plain,0,plain.Length);compressed=ms.ToArray();}
      byte[] salt=new byte[16],iv=new byte[16];using(RNGCryptoServiceProvider rng=new RNGCryptoServiceProvider()){rng.GetBytes(salt);rng.GetBytes(iv);}
      byte[] key=new Rfc2898DeriveBytes(passphrase,salt,100000).GetBytes(32);
      byte[] cipher;using(Aes aes=Aes.Create()){aes.Key=key;aes.IV=iv;aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.PKCS7;using(ICryptoTransform enc=aes.CreateEncryptor())cipher=enc.TransformFinalBlock(compressed,0,compressed.Length);}
      byte[] result=new byte[Magic.Length+1+salt.Length+iv.Length+cipher.Length];int p=0;
      Buffer.BlockCopy(Magic,0,result,p,Magic.Length);p+=Magic.Length;result[p++]=1;
      Buffer.BlockCopy(salt,0,result,p,salt.Length);p+=salt.Length;Buffer.BlockCopy(iv,0,result,p,iv.Length);p+=iv.Length;Buffer.BlockCopy(cipher,0,result,p,cipher.Length);
      return result;
    }
    internal static CloudPayload Decrypt(byte[] blob,string passphrase){
      int head=Magic.Length+1;
      if(blob.Length<head+32||!Magic.SequenceEqual(blob.Take(Magic.Length)))throw new InvalidDataException("bad magic");
      byte[] salt=blob.Skip(head).Take(16).ToArray(),iv=blob.Skip(head+16).Take(16).ToArray(),cipher=blob.Skip(head+32).ToArray();
      byte[] key=new Rfc2898DeriveBytes(passphrase,salt,100000).GetBytes(32);
      byte[] compressed;using(Aes aes=Aes.Create()){aes.Key=key;aes.IV=iv;aes.Mode=CipherMode.CBC;aes.Padding=PaddingMode.PKCS7;using(ICryptoTransform dec=aes.CreateDecryptor())compressed=dec.TransformFinalBlock(cipher,0,cipher.Length);}
      byte[] plain;using(MemoryStream input=new MemoryStream(compressed))using(GZipStream gz=new GZipStream(input,CompressionMode.Decompress))using(MemoryStream output=new MemoryStream()){gz.CopyTo(output);plain=output.ToArray();}
      return JS.Deserialize<CloudPayload>(Encoding.UTF8.GetString(plain));
    }
  }
}
