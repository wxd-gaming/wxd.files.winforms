# 工作区规则

## 模块边界（2026-12-18 起永久生效）

1. **只更新 WPF 模块**：`wxd.files.wpf/`，以及它的测试工程 `wxd.files.wpf.ContrastTests/`、`wxd.files.wpf.TableTests/`。
2. **WinForms 模块永久冻结**：`wxd.files.winforms/` 下不再新增、修改或删除任何文件。
3. **两个模块不得相互引用**：WPF 不链接、不引用 WinForms 的源码、工程或目录资源（图标等也要 WPF 自带一份）；WinForms 也不引用 WPF。需要的能力在各自模块内自带副本实现。
   - WPF 的逻辑层副本在 `wxd.files.wpf/Reused/`，数据库层在 `wxd.files.wpf/Db/`，图标在 `wxd.files.wpf/icons/` 与 `wxd.files.wpf/app.ico`。
4. 任何例外都必须由用户明确授权；未授权时按第 1–3 条执行。
