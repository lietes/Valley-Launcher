using System.Runtime.CompilerServices;

// 扫描器需要在第二遍交叉检查后补写 Issues，但又不希望这个 setter 暴露给界面层。
[assembly: InternalsVisibleTo("ValleyLauncher.Infrastructure")]
