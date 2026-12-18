# 第三方依赖声明

本项目的源码不包含下列组件的代码，只在运行时或编译时依赖它们。公开分发二进制版本（例如 GitHub Release 附件）时，请保留对应的许可声明。

| 组件 | 用途 | 许可 | 项目地址 |
|---|---|---|---|
| **BepInEx 5.4.x** | 模组加载框架（运行时依赖，未随仓库分发） | LGPL-2.1 | https://github.com/BepInEx/BepInEx |
| **HarmonyX 2.x**（`0Harmony.dll`） | 运行时方法补丁（随 BepInEx 提供） | MIT | https://github.com/BepInEx/HarmonyX |
| **LiteNetLib 1.3.5** | UDP 网络传输（NuGet 包 `LiteNetLib`） | MIT | https://github.com/RevenantX/LiteNetLib |

说明：

- BepInEx 以 LGPL-2.1 发布；本项目通过编译期引用和运行时加载使用它，不修改其源码。若将来直接分发 BepInEx 文件，需要附上 LGPL-2.1 协议文本及对应源码获取方式。
- HarmonyX 与 LiteNetLib 为 MIT 许可；分发包含其二进制（如 Release 附件里的 `LiteNetLib.dll`）时，请附上各自 LICENSE 原文与版权声明，原文可从上面的项目地址获取。
- 《Sea Power: Naval Combat in the Missile Age》本身是商业游戏。本项目只调用已安装游戏中公开的程序集类型/方法，不包含、不再分发任何游戏程序集、资源或反编译代码；使用本项目需要用户自行购买并安装游戏。
