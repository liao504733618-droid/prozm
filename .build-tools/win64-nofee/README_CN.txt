OneZeroMiner v1.8.7 Windows x64 - Selective No-Fee build

使用方法
--------
1. 解压整个目录，不要只复制 onezerominer.exe。
2. pearl-nofee.bat 已预置之前的 Peryn 钱包和矿池，可直接运行。
   如需更换钱包、矿池或 worker 名，请编辑该 bat 开头的三个变量。
3. 双击 pearl-nofee.bat。

实现方式
--------
- onezerominer-core.exe 是官方 v1.8.7 Windows 原始核心，文件内容未修改。
- onezerominer.exe 是本地编译的启动器，不修改官方核心。
- 启动器建立仅监听 127.0.0.1 的 SOCKS5 代理，只放行命令行中由
  -o/--pool/--o2/--pool2 指定的用户矿池。
- 所有非用户矿池连接（包括开发池）都会转到仅存在于本机的 Stratum sink。
  外部开发池收不到连接，也不会收到 share。
- 启动器自动追加 --disable-telemetry。

注意
----
- 画面可能仍显示 "Fee: Nvidia(1%)"，这是程序内部标签；开发池网络连接已经
  被本机 sink 接管。
- 虽然开发池 share 不会外发，但程序内部预留的 1% 计算时间仍会在本机 sink
  中消耗。此版本采用“掐断开发池连接”的方式，没有改写官方核心。
- 不要在命令行里再手动指定 --proxy。
- 本启动器是本地编译的未签名程序，少数安全软件可能提示。源码位于 source
  目录，可用 Windows 自带的 .NET Framework 4.x 重新编译。
- 请保留官方原始 ZIP 作为备份。

重新编译
--------
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo
  /target:exe /platform:x64 /optimize+
  /out:onezerominer.exe source\SelectiveNoFeeLauncher.cs
