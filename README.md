<div align="center">

# 隐匣 HideBox

把 Windows 11 上的文件和文件夹藏起来，输入密码，在原来的位置打开。

**[下载最新版](https://github.com/anicomplex/Yinxia/releases/latest)**　·　[使用说明](使用说明.txt)　·　[MIT 许可证](LICENSE)

<img src="docs/list.png" width="760" alt="隐匣主界面：列出隐藏的文件和文件夹，每一项都有“打开”按钮">

</div>

藏好以后，在原来的位置，资源管理器、WinRAR、7-Zip 和搜索软件都看不到它，也搜不到名字。打开时它回到原位，照常使用；关闭窗口时自动藏回去。

## 功能

- **原位打开**：拖进窗口就藏起来，点“打开”回到原来的位置
- **密码可设可不设**：新密码留空，就是清除密码
- **密码帮手**：生成好记的密码，留一句提示，打印密码卡
- **伪装空间**：输入警报密码，或者连续输错密码，打开的是另一个保险箱
- **外观**：8 套配色，浅色和深色，界面动效

| 生成密码 | 伪装空间 |
| :---: | :---: |
| <img src="docs/password.png" alt="帮你想一个密码，并显示有多难猜"> | <img src="docs/decoy.png" alt="设置警报密码，挑选伪装空间里放什么"> |
| **配色和设置** | **深色** |
| <img src="docs/settings.png" alt="设置页：配色、明暗、动效和密码"> | <img src="docs/lock-dark.png" alt="深色的锁定页，落日配色"> |

## 开始用

1. 在[下载页](https://github.com/anicomplex/Yinxia/releases/latest)下载 `HideBox-*.zip` 并解压。
2. 双击 `HideBox.exe`，不用安装。设一个密码，不想要就空着。
3. 把要藏的文件或文件夹拖进窗口，点“开始隐藏”。

程序没有数字签名，Windows 可能会拦一下：点“更多信息”，再点“仍要运行”。开着“智能应用控制”的电脑会直接拦住，不能单独放行。

## 用之前要知道

> [!WARNING]
> **忘了密码就再也打不开**，没有任何找回办法。它也不是备份，重要的东西请另外留一份。

- 重装系统或格式化磁盘之前，先把所有项目“永久放回原处”。
- 打开期间，任何人都能看到。不设密码时，谁打开隐匣都能看到里面的东西。
- 它藏得住内容和名字，藏不住自己：仔细找的人能发现一个叫 `.hbx` 的系统文件夹。
- “快速隐藏”只加密名字和每个文件的开头，懂行的人有可能恢复出一部分；重要的东西请用“完整加密”。

其他做不到的事见[使用说明](使用说明.txt)第八节。建议先拿一个复制出来的文件夹试一遍。

## 自己编译

双击 `build.bat`，用 Windows 自带的编译器就能编译，第三方库会自动从 NuGet 下载。

每次改动代码，都会在 GitHub 的 Windows 11（ARM64）和 Windows Server 2025（x64）虚拟机上编译、测试，并把界面操作一遍，见 [Actions](https://github.com/anicomplex/Yinxia/actions)。

## 许可证

[MIT](LICENSE)。界面使用 [WPF UI](https://github.com/lepoco/wpfui)（MIT），第三方组件的许可原文见[第三方许可.txt](第三方许可.txt)。
