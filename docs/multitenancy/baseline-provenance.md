# MT-00 — Baseline provenance và trạng thái nhập

| Thuộc tính | Giá trị |
| --- | --- |
| Source repo | https://github.com/chung6a8m/serenity-api |
| Source commit | `288a1c714e9f9d206705ef6227654c017e6a33fd` |
| Source Git tree | `49b9f37384669197bf5bc5b3861ba60f23ef8cb7` |
| Destination | https://github.com/chung6a8m/serenity-api-multi-tenant |
| Import commit | `f8c7cb4ff3fb4e08d8c624530a1cd742c62f9cc3` |
| Imported paths | **412 tracked blobs**, all file modes `100644` |
| Check | **Import commit Git tree SHA == source commit Git tree SHA** |
| History | New independent destination history; source commit history **không** được sao chép |
| Test claim | Source tree verified. Build/test/tenant-isolation **NOT_VERIFIED** on imported destination commit |

Import commit giữ nguyên `README.md`, `AGENTS.md`, source, test, scripts, docs, upstream license/notice. Commit tiếp theo dành riêng cho scope/ADR/roadmap MT-00 (thay README/AGENTS và thêm tài liệu `docs/multitenancy`), không sửa runtime baseline. Khi đối chiếu hành vi nguồn, dùng **import commit** làm mốc, không dùng SHA của commit tài liệu.

Tất cả `docs/evidence/SAPI-*` được giữ nguyên dưới dạng bằng chứng một tenant của dự án nguồn. Việc chúng xuất hiện trong repo đích không biến thành test đa tenant. Không tái sử dụng token/secret hoặc ghi evidence giả.
