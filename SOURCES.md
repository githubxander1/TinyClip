# 来源与依赖说明

## 在线内容

无。轻剪贴不联网，不使用任何在线 API、RSS 或第三方内容源。

## 第三方运行时依赖

无。程序使用 C#、WPF 和 Win32 剪贴板监听，依赖 Windows 自带的 .NET Framework 4.8，不附带、不下载任何第三方库或运行时。

## 历史数据格式

- `Data\history.dpapi`：使用 Windows DPAPI（ProtectedData）加密的本地历史，密钥绑定当前 Windows 用户。
- `Data\preferences.json`：窗口位置与使用偏好，明文 JSON。

## 构建

`build.ps1` 调用 Windows 自带 .NET Framework C# 编译器（csc.exe），不访问网络、不下载依赖。发布包未进行代码签名。
