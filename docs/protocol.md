# Giao thức QLPM — phiên bản 1 (M0 + M1)

Tài liệu này mô tả đúng những gì code đang làm sau M0 và phần M1 đã xong. Code nằm ở `src/QLPM.Core`.

## 0. Cổng mạng (đổi ngày 2026-12-13)

| Cổng | Giao thức | Ai mở | Dùng cho | Cấu hình |
| --- | --- | --- | --- | --- |
| 47743 | TCP, nghe | Console (máy GV) | Kênh TLS Agent ↔ Console (§3) | `teacher.json` → `tlsPort`; `student.json` → `teacherPort` |
| 47744 | UDP, nghe | Console (máy GV) | Trả lời gói dò phòng (§2) | `teacher.json` → `discoveryPort`; `student.json` → `discoveryPort` |
| 47745 | UDP multicast `239.255.77.77` | Agent (máy HS) nhận | Chiếu H.264 (§13) | `teacher.json` → `multicastGroup`, `multicastPort` (Console gửi kèm trong lệnh chiếu) |
| cổng tạm | UDP | Agent | Gửi gói dò, nhận trả lời | không |
| 9 | UDP, chỉ gửi | Console, máy HS làm wake-proxy | Wake-on-LAN | không |
| 11434 | TCP, chỉ kết nối ra `127.0.0.1` | Console | Ollama (trợ lý AI cục bộ), nếu bật | `teacher.json` → `ai` |

Agent và Helper không nghe cổng TCP nào. Helper nói chuyện với Agent qua named pipe, không qua mạng. Bài giảng/game chạy trong WebView2 bằng tên miền ảo, không mở cổng.

**Vì sao đổi khỏi 7443/7444/7445.** Bản 0.1.0 dùng TCP 7443, đúng cổng của NetClass/PN.ClassControl (phần mềm quản lý phòng máy mà QLPM tham khảo; cổng đọc từ `student.json` của họ). Hai chương trình cùng nghe 7443 trên một máy GV thì:

- NetClass mở trước: Console QLPM không mở được cổng và báo lỗi.
- QLPM mở trước, rồi mở NetClass: NetClass vẫn mở được, và QLPM đang chạy bình thường thì mất máy HS (Andy gặp ngày 2026-12-13). Windows cho chương trình mở sau nghe cùng cổng trên một IP cụ thể (vd. `192.168.1.10:7443`) khi QLPM nghe ở `0.0.0.0` mà không dùng `SO_EXCLUSIVEADDRUSE`, và địa chỉ cụ thể thắng địa chỉ chung: kết nối mới từ máy HS tới IP đó đi vào NetClass. Máy HS QLPM từ chối chứng chỉ NetClass (sai vân tay) nên không vào được phòng. Đây là suy luận khớp triệu chứng; kiểm chứng bằng `netstat -ano | findstr :7443` khi cả hai cùng chạy: sẽ thấy hai dòng LISTENING (`0.0.0.0:7443` của QLPM và `<IP>:7443` của NetClass).

Cổng mới 47743–47745 không có trong danh sách cổng IANA/nmap, và nằm dưới dải cổng động của Windows (49152–65535). Không có cổng nào chắc chắn không ai dùng; vì vậy cổng nào cũng đổi được trong `teacher.json`.

**Khi cổng đã có chương trình khác giữ**, Console không chen vào (không `SO_REUSEADDR`, không tắt chương trình kia). Nó dừng mở phòng và báo:

- tên chương trình và PID đang giữ cổng (đọc bảng `GetExtendedTcpTable`/`GetExtendedUdpTable` của Windows), hoặc
- cổng nằm trong dải Windows giữ riêng (`netsh int ipv4 show excludedportrange`; Hyper-V, WSL, Docker hay giữ các dải này), hoặc
- Windows từ chối (`AccessDenied`),

kèm cách sửa: đổi cổng trong `teacher.json`, xuất lại cấu hình máy HS, mở tường lửa cổng mới. Nếu UDP lỗi thì cổng TCP vừa mở được đóng lại ngay. Cả socket TCP lẫn UDP dò phòng đều mở độc quyền (`ExclusiveAddressUse`), nên chương trình mở sau không chen vào cổng của Console được nữa (nó sẽ báo lỗi, Console vẫn giữ máy HS). Ngoại lệ: socket độc quyền vừa đóng mà còn kết nối cũ (TIME_WAIT) thì Windows chặn bind độc quyền thêm vài phút. Khi bind độc quyền lỗi mà không có chương trình nào đang nghe cổng, Console mở lại kiểu thường và ghi cảnh báo vào nhật ký, để GV dừng rồi mở lại phòng không phải đợi.

**Chuyển cấu hình cũ.** `teacher.json` có đúng `tlsPort` 7443 và `discoveryPort` 7444 được đổi sang 47743/47744 khi Console đọc; `multicastPort` 7445 đổi sang 47745. `student.json` có đúng cặp `teacherPort` 7443, `discoveryPort` 7444 cũng vậy (Agent, Helper và trình cài bản mới). Cổng GV đã tự đổi khác cặp cũ thì giữ nguyên. Máy HS còn chạy Agent bản 0.1.0 vẫn dò ở 7444 nên sẽ không thấy Console mới: cài lại bản mới cho máy HS. Trình cài GV tạo lại luật tường lửa theo cổng mới (luật cùng tên được thay).

## 1. Danh tính và gốc tin cậy

- **Khóa GV**: một cặp khóa ECDSA P-256, bọc trong chứng chỉ X.509 tự ký (`CN=QLPM Teacher <máy>`, EKU serverAuth, hạn 10 năm). Khóa này dùng cho **cả** TLS server **lẫn** ký lệnh.
- Khóa lưu ở `%LocalAppData%\QLPM\teacher-identity.bin`: file PFX được mã hóa DPAPI theo tài khoản Windows của GV. Người khác đăng nhập cùng máy không giải mã được.
- **Vân tay** = SHA-256 của SubjectPublicKeyInfo (khóa công khai), viết thành 64 ký tự hex in hoa. Vân tay được pin theo khóa, không theo chứng chỉ.
- Máy HS pin vân tay này trong `student.json`. **Không có `roomKey`** hay bí mật dùng chung nào. File cũ có `roomKey` vẫn đọc được, nhưng trường đó bị bỏ qua.

## 2. Dò GV (UDP, cổng 47744)

```
Agent → broadcast   {"t":"discover","v":1,"room":"PHONG-TIN-1"}
Console → unicast   {"t":"teacher","v":1,"room":"PHONG-TIN-1","port":47743,"fp":"<64 hex>","name":"<tên GV>"}
```

- Agent gửi gói dò tới 255.255.255.255, tới broadcast có hướng của từng card IPv4 đang bật, và tới 127.0.0.1.
- **Khác mạng con (nhiều Wi-Fi/VLAN, thêm ngày 2026-12-18).** Broadcast không qua router, nên máy HS ở Wi-Fi/VLAN khác dải IP với máy GV không nhận được trả lời. Agent hỏi thêm bằng unicast, theo thứ tự:
  1. IP GV lần trước tìm thấy (nhớ trong lúc Agent chạy);
  2. `teacherHints` trong `student.json`: IP các card của máy GV lúc Console xuất file (card thật trước, card ảo Hyper-V/WSL sau, bỏ 169.254.x), tối đa 8 mục, có thể là tên máy;
  3. broadcast như trên;
  4. nếu vẫn không thấy: từng địa chỉ trong `discoveryNetworks` (CIDR, tiền tố 16–32, tổng tối đa 4096 địa chỉ ≈ 4 dải /22), nghỉ 5 ms sau mỗi 256 gói, tối đa mỗi phút một lượt. GV khai báo ở `teacher.json` → `discoveryNetworks`, Console chép vào `student.json` khi xuất.
  
  Mọi gói trả lời vẫn phải đúng phòng và đúng vân tay, nên hỏi thêm địa chỉ không làm giảm an toàn. Gói dò không đi qua NAT theo chiều vào: nếu mỗi Wi-Fi là một router riêng có NAT, máy HS phía sau NAT vẫn hỏi được máy GV ở mạng phía trên (gói trả lời đi ngược qua NAT), nhưng máy GV nằm sau NAT của router khác thì máy HS không tới được.
- **Giới hạn:** `teacherHints` là IP lúc xuất file. Máy GV nhận IP mới qua DHCP thì gợi ý cũ hết đúng; khi đó chỉ còn broadcast (cùng mạng con) và `discoveryNetworks`. Cách chắc nhất là đặt IP cố định (DHCP reservation) cho máy GV trên router, hoặc điền IP máy GV ở trình cài HS (`teacherHost`).
- **Tường lửa:** luật của Console (máy GV) và Agent (máy HS) nhận từ `LocalSubnet` và các dải nội bộ 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 (trước đây chỉ `LocalSubnet`, nên máy HS khác mạng con bị tường lửa máy GV chặn dù đã biết IP). Kết nối TLS vẫn cần xác thực máy (§7) và đúng vân tay GV.
- **Router/Wi-Fi phải cho đi:** UDP 47744 và TCP 47743 giữa các mạng con. Wi-Fi khách (guest) và "AP/client isolation" thường chặn liên lạc giữa máy với nhau: QLPM không vượt qua được, phải tắt trên router.
- Gói trả lời **không được tin**. Agent bỏ gói nào sai phòng hoặc có `fp` khác vân tay đã pin, và ghi cảnh báo. Ngay cả gói khớp cũng chỉ cho Agent biết địa chỉ; danh tính GV vẫn được xác minh lại ở bước TLS.
- Nếu `teacherHost` trong `student.json` khác rỗng, Agent bỏ qua bước dò và kết nối thẳng tới host đó.
- Mỗi gói dài tối đa 1024 byte.
- **Không khai báo `discoveryNetworks`** thì bước 4 quét dải /22 quanh IP của từng card thật của máy HS (vd. 192.168.1.20 → 192.168.0.0–192.168.3.255), tối đa 4 dải. Mọi lần quét đều bỏ mạng con của chính máy HS (broadcast đã phủ, và unicast tới cả mạng LAN sinh hàng trăm yêu cầu ARP). Socket dò tắt `SIO_UDP_CONNRESET` để lỗi ICMP từ các địa chỉ không ai nghe không làm hỏng vòng nhận.

### 2a. Liệt kê phòng và ghép đôi lần đầu (cài máy HS không cần student.json, thêm ngày 2026-12-19)

```
Trình cài HS → broadcast  {"t":"discover","v":1,"room":"*"}
Mọi Console → unicast     {"t":"teacher","v":1,"room":"<phòng của nó>","port":47743,"fp":"<64 hex>","name":"<tên GV>"}
```

- `room = "*"`: mọi Console trả lời bằng phòng của chính nó. `installer\scripts\find-rooms.ps1` liệt kê các phòng đang mở (dùng khi chẩn đoán; từ 12/2026 trình cài HS không dò máy GV nữa, chỉ ghi tên phòng rồi Helper tự ghép). Trả lời chỉ chứa thông tin công khai.
- Máy GV đang tắt: gõ tên phòng, để trống vân tay. `student.json` khi đó có `teacherFingerprint: ""` = **chưa ghép đôi**: máy không tin GV nào, Helper từ chối mọi lệnh ký (`not-configured`), Agent không kết nối và chỉ đọc lại `student.json` sau mỗi lần dò.
- **Ghép đôi (trust on first use)** do Helper (SYSTEM) làm, mỗi 10 giây khi chưa ghép (`TeacherPairing`):
  1. hỏi tên phòng (IP gợi ý + broadcast, không ai trả lời thì quét dải như bước 4), bỏ trả lời từ chính máy HS (loopback và mọi IP của máy, để học sinh không tự dựng Console giả trên máy mình);
  2. đúng **một** vân tay trả lời, hỏi lại lần hai sau 1 giây vẫn đúng một vân tay đó (nhiều vân tay = trùng tên phòng hoặc có máy giả: **không ghép**, ghi cảnh báo);
  3. kết nối TLS tới máy đó: SPKI của chứng chỉ phải đúng vân tay đã xưng;
  4. ghi vân tay và IP máy GV vào `student.json` (file chỉ SYSTEM/Admin sửa được). Từ đó chỉ đổi được bằng đổi khóa đã ký (§ đổi khóa GV).
- Máy HS mới vẫn phải được GV bấm **Duyệt máy** trên Console (xác thực máy, §7), nên máy lạ ghép được cũng chưa vào được phòng.
- Console khi mở phòng hỏi thử tên phòng trong mạng; có máy GV khác cùng tên thì ghi cảnh báo để GV đổi tên (tên mặc định `PHONG-1` dễ trùng giữa các phòng).
- **Rủi ro còn lại:** ghép lần đầu tin máy GV trả lời trong mạng. Kẻ gian mở Console cùng tên phòng trước khi GV thật mở (và GV thật chưa mở) có thể được ghép. Muốn chắc chắn: chọn phòng trong danh sách lúc cài (đối chiếu "mã" 8 ký tự với vân tay trên Console), hoặc cài bằng `student.json`.

## 3. Kênh TLS (TCP, cổng 47743)

- Agent luôn là bên kết nối tới Console. TLS 1.2 hoặc 1.3, SNI cố định là `qlpm-teacher`.
- Agent chấp nhận chứng chỉ server **chỉ khi** SHA-256(SPKI) khớp vân tay đã pin. Chuỗi CA và tên máy không được xét.
- Chưa có xác thực máy HS (mTLS). Xem mục 7.

### Khung (frame)

`[4 byte độ dài, big-endian][payload JSON UTF-8]`. Độ dài phải nằm trong khoảng 1 đến 4 MiB. Frame có độ dài sai, JSON hỏng hoặc kiểu thông điệp lạ đều làm đóng kết nối.

### Thông điệp (`"t"` là kiểu)

| t | Chiều | Trường |
| --- | --- | --- |
| `hello` | Agent → Console (bắt buộc là thông điệp đầu tiên, trong 10s) | protocolVersion, roomId, machineName, userName, agentVersion, osVersion, macAddresses (M1, tối đa 16) |
| `welcome` | Console → Agent | protocolVersion, teacherName, heartbeatSeconds |
| `hb` | hai chiều | seq, sentAt, helperStatus (Agent gửi: `ok` hoặc `unreachable`) |
| `cmd` | Console → Agent | command: SignedCommand |
| `result` | Agent → Console | commandId, ok, error, data |
| `bye` | hai chiều | reason (`wrong-room`, `protocol-version`, `replaced`, `heartbeat-timeout`, `console-stop`…) |
| `thumb` | Agent → Console (M1) | seq, width, height, quality, jpeg (base64) hoặc null + unavailable (`locked`) |
| `hand` | Agent → Console (M1) | raised |

### Heartbeat và failsafe

- Chu kỳ mặc định là 5s và được báo trong `welcome`. Mỗi bên ngắt kết nối nếu không nhận được thông điệp nào trong 3 chu kỳ.
- Khi mất kết nối, Agent gọi hook `OnConnectionLost`, rồi kết nối lại với backoff 1s, 2s, 4s… tối đa 30s, cộng thêm jitter. Ở M0 hook này chỉ ghi log; từ M3 nó sẽ mở lại Internet và hủy chính sách đang áp dở.
- Cùng tên máy kết nối lại thì phiên cũ bị đóng (`replaced`).
- Máy chưa xác thực được mà trùng tên một máy đã duyệt đang kết nối từ địa chỉ khác thì bị từ chối (`bye` với `name-in-use`, nhật ký ghi `student.reject`), để máy lạ không đẩy được máy thật ra khỏi phòng.

## 4. Lệnh ký

```
CommandBody  = { id, type, roomId, target, issuedAt, expiresAt, args? }
SignedCommand = {
  body:      base64( JSON(CommandBody) ),
  signerKey: base64( SPKI khóa GV ),
  signature: base64( ECDSA-P256-SHA256-P1363( "QLPM-CMD-v1\n" || bytes(body) ) )
}
```

Chữ ký phủ đúng các byte của `body`, nên không cần chuẩn hóa JSON. Chuỗi tiền tố `QLPM-CMD-v1\n` ngăn việc lấy một chữ ký từ ngữ cảnh khác đem dùng lại.

**Thứ tự kiểm tra**, ở Agent và **độc lập lần nữa ở Helper**:

1. `fingerprint(signerKey)` khớp vân tay đã pin, nếu không thì `untrusted-signer`.
2. Chữ ký đúng, nếu không thì `bad-signature`.
3. `roomId` khớp, nếu không thì `wrong-room`. `target` bằng tên máy này hoặc `*`, nếu không thì `wrong-target`.
4. `0 < expiresAt − issuedAt ≤ 10 phút`, nếu không thì `bad-lifetime`. Mặc định Console cho lệnh sống 2 phút.
5. Thời điểm hiện tại nằm trong `[issuedAt − 5', expiresAt + 5']` (cho phép lệch giờ ±5 phút), nếu không thì `not-yet-valid` hoặc `expired`.
6. `id` chưa từng gặp, nếu đã gặp thì `replay`. Id được nhớ tới khi lệnh hết hạn; bộ nhớ đầy thì từ chối (fail-closed).

`body` tối đa 2.900.000 byte (đủ cho đề có ảnh ở mức trần, mã base64 rồi vẫn vừa một frame 4 MB), quá mức là `malformed`. Bản Học sinh build trước ngày 24/12/2026 chỉ nhận 256 KB nên đề nhiều ảnh cần cài lại máy HS.

Lệnh M0:

| type | Ai xử lý | Kết quả |
| --- | --- | --- |
| `agent.ping` | Agent | machine, user, time |
| `helper.status` | Agent chuyển nguyên văn sang Helper | version, account, isSystem, isService, processId, uptimeSeconds |
| `screen.thumbs.start` | Agent (M1) | args `{maxWidth 64–1280, intervalMs 200–10000}`; bật dải chỉ báo "GV đang xem màn hình" |
| `screen.thumbs.stop` | Agent (M1) | tắt luồng ảnh và dải chỉ báo |
| `msg.show` | Agent (M1) | args `{text ≤2000, url?}`; url chỉ http/https, học sinh tự bấm mới mở |
| `hand.lower` | Agent (M1) | GV hạ tay giúp học sinh |

## 5. Agent ↔ Helper (named pipe `\\.\pipe\QLPM.Helper.v1`)

- Dùng cùng định dạng frame như kênh TLS. Yêu cầu có dạng `{op:"ping"}` hoặc `{op:"exec", command: SignedCommand}`; phản hồi có dạng `{ok, error, data}`.
- `ping` không cần chữ ký và chỉ trả về phiên bản.
- `exec` **luôn được verify lại** bằng vân tay đọc từ `%ProgramData%\QLPM\student.json`. Chỉ SYSTEM và Administrators ghi được file này. Helper có bộ chống phát lại riêng. Helper không tin Agent.
- ACL của pipe: SYSTEM và Administrators có toàn quyền, Authenticated Users chỉ được đọc/ghi (không được tạo instance).

## 6. Audit

`%LocalAppData%\QLPM\audit\console-audit.jsonl` là file JSON Lines. Mỗi dòng có dạng `{seq, ts, action, data, prev, hash}`, trong đó `hash = SHA-256(seq|ts|action|data|prev)`. Hàm `AuditLog.Verify` phát hiện khi có dòng bị sửa, bị xóa hoặc bị chèn ở giữa.

Các sự kiện được ghi: `console.start/stop`, `identity.created`, `config.exported`, `student.connect/disconnect`, `command.issued`, `command.result`.

Tham số lệnh dài hơn 32.000 ký tự (đề có ảnh) chỉ ghi `id`, độ dài và SHA-256.

## 7. Giới hạn đã biết của M0 (làm ở các mốc sau)

- ~~Chưa xác thực máy HS.~~ Đã làm: xem mục 12.
- **Pipe squatting.** Khi Helper không chạy, tiến trình của học sinh có thể tạo pipe trùng tên. Nó không lấy được quyền gì (lệnh đều có chữ ký), nhưng có thể trả trạng thái giả cho Agent. Kế hoạch: Agent kiểm tra tiến trình server của pipe chạy dưới tài khoản SYSTEM.
- ~~Audit chưa chống được việc cắt đuôi file.~~ Đã làm bằng nhân chứng trên máy HS: xem mục 12.
- **Chưa có quy trình xoay khóa GV.** Đổi khóa thì phải cài lại `student.json` trên mọi máy. Cần thiết kế lệnh "pin vân tay mới" được ký bằng khóa cũ.
- **Phụ thuộc đồng hồ.** Máy HS lệch giờ quá 5 phút sẽ từ chối lệnh. Phòng máy cần đồng bộ giờ (NTP/w32time).
- **Agent chưa có giao diện.** Chưa có banner minh bạch kiểu "GV có thể xem màn hình", sẽ thêm ở M1.

## 8. M1: giám sát, giơ tay, tin nhắn, bật máy

- **Ảnh màn hình thu nhỏ.** Agent chụp bằng GDI (BitBlt) và thu nhỏ về `maxWidth` (Console mặc định dùng 400 px, chu kỳ 1s). Nén JPEG với chất lượng thích ứng 25–80: gửi chậm hơn ½ chu kỳ thì giảm 10, chậm hơn ¼ chu kỳ thì giảm 5, nhanh hơn 1/10 chu kỳ thì tăng 5. Agent chỉ chụp khung tiếp theo khi khung trước đã gửi xong. Khung không đổi (so bằng hash XxHash64 của điểm ảnh) thì không gửi, nhưng cứ 10s vẫn gửi lại một lần. Khi màn hình khóa hoặc đang ở secure desktop, Agent gửi `unavailable: "locked"`.
- **Minh bạch.** Suốt thời gian luồng ảnh chạy, máy HS hiện một dải đỏ "Giáo viên đang xem màn hình của bạn" ở góc phải dưới. Dải này luôn nằm trên cùng, chuột bấm xuyên qua được, và học sinh không đóng được. Luồng ảnh tự dừng khi mất kết nối.
- **Giơ tay.** Học sinh dùng icon khay (menu hoặc nhấp đúp). Nếu đang mất kết nối, trạng thái giơ tay được gửi lại khi kết nối lại. Console hiện ✋, viền cam và phát âm báo. Sự kiện được ghi audit.
- **Wake-on-LAN.** Agent báo MAC của các card vật lý trong `hello`. Console lưu danh sách máy của từng phòng ở `%LocalAppData%\QLPM\rooms\{phòng}.json`, nên máy đang tắt vẫn hiện trên lưới. Magic packet gửi tới cổng UDP 9, qua 255.255.255.255 và broadcast có hướng của từng card, theo đợt 5 máy cách nhau 3s. WOL không qua được router/VLAN; cần wake-proxy (M5).
- Các lệnh M1 đều đi qua cơ chế lệnh ký như mục 4, kể cả lệnh nhẹ. Như vậy chỉ có một đường lệnh duy nhất để kiểm soát và audit.

**Còn lại của M1, cần máy ảo hoặc máy thật để kiểm:** hành vi khi khóa màn hình hay chuyển người dùng (Fast User Switching), nhiều màn hình có DPI khác nhau, băng thông thật khi cả phòng 30–40 máy, WOL thật (cần BIOS bật WOL và máy cắm dây mạng).

## 9. M2: khóa màn hình, điều khiển, chiếu màn hình

Lệnh mới, đều là lệnh ký như mục 4:

| Lệnh | Args | Tác dụng trên máy HS |
|---|---|---|
| `screen.blank` / `screen.unblank` | `BlankArgs { text? }` (≤200 ký tự) | Phủ đen mọi màn hình, nuốt chuột/bàn phím bằng hook `WH_KEYBOARD_LL`/`WH_MOUSE_LL`, đẩy lại lên trên cùng mỗi 0,5s. |
| `control.start` / `control.stop` | `ControlArgs { stream, maxWidth=1600, intervalMs=100, viewOnly, projected, display?, minQuality?, maxQuality? }` | Gửi luồng hình độ phân giải cao gắn `stream`; nếu không `viewOnly` thì nhận gói `input` của đúng `stream` đó. HS thấy dải cam ở cạnh trên: "Giáo viên đang điều khiển máy của bạn" (hoặc "đang xem chi tiết"). `display`: màn hình cần chụp (id thiết bị như `\\.\DISPLAY2`, `primary` hoặc `all`); không có = cả màn hình ảo như Agent cũ. Khi chụp một màn hình, tọa độ chuột trong gói `input` vẫn tính 0..65535 trên ảnh đã chụp; Agent đổi sang màn hình ảo trước khi `SendInput`. `minQuality`/`maxQuality`: khoảng JPEG cho nén thích ứng (0 = 25–80). Kết quả `control.start` có `display` (màn hình đang chụp) và `displays` (danh sách `{id, label, width, height, primary}`) để Console cho chọn khi máy có từ 2 màn hình. |
| `present.start` / `present.stop` | `PresentArgs { stream, lockInput=true }` | Hiện luồng hình GV gửi tới. `lockInput`: phủ toàn màn hình và chặn input; không thì là cửa sổ toàn màn hình HS vẫn Alt+Tab đi được. |

**Gói mới:**
- `thumb` có thêm `stream`. `stream` null là ảnh lưới như M1. Khác null là khung của một phiên: Agent → Console cho phiên điều khiển, Console → Agent cho phiên chiếu.
- `input` (Console → Agent): `{ stream, events: [{kind, x, y, button, delta, vk, down}] }`, tối đa 256 sự kiện mỗi gói. `kind` là `move` (x, y từ 0 đến 65535 trên toàn màn hình ảo), `btn` (0 trái, 1 phải, 2 giữa), `wheel` (±1200) hoặc `key` (mã phím ảo 1–254). Console gom sự kiện mỗi ~15 ms, các lần di chuột liên tiếp chỉ giữ vị trí cuối.

**Vì sao gói `input` không ký từng gói:** một giây có hàng chục gói, ký từng gói tốn mà không thêm an toàn. Agent chỉ nhận `input` khi có phiên mở bằng lệnh ký `control.start`, phiên không ở chế độ chỉ xem, và `stream` trùng id phiên. Gói cũng chỉ đến qua kết nối TLS đã pin vân tay GV. Agent kiểm tra lại phạm vi từng sự kiện trước khi gọi `SendInput`.

**Failsafe khi mất kết nối GV:** Agent tự mở khóa màn hình, dừng chiếu, kết thúc phiên điều khiển và nhả mọi phím/nút chuột đang giữ. Học sinh không bao giờ bị kẹt ở màn hình khóa vì GV tắt máy hay rớt mạng. Console cũng nhả phím khi cửa sổ điều khiển mất focus (Alt+Tab).

**Chiếu màn hình 1 HS cho cả lớp:** trong cửa sổ điều khiển, GV bấm "Chiếu máy này cho cả lớp". Console gửi lại `control.start` cùng id phiên với `projected: true`, theo mức chất lượng chiếu (không phải mức điều khiển). Máy HS đó hiện dải "Màn hình của bạn đang được chiếu cho cả lớp", không tắt được. Console chuyển tiếp từng khung của phiên tới các máy khác qua `present.start` / `thumb`, đổi `stream` sang id buổi chiếu. Máy nguồn không bị khóa input. Mỗi lúc chỉ có một buổi chiếu: bắt đầu chiếu HS sẽ dừng buổi chiếu màn hình GV và ngược lại. Audit ghi `present.start` kèm `source`.

**Màn hình và chất lượng (2026-12-08):** máy GV có từ 2 màn hình thì khi bấm "Chiếu màn hình GV" Console hỏi chiếu màn hình nào (có ảnh xem trước) và mức chất lượng; lựa chọn lưu ở `teacher.json` (`presentDisplay`, `presentQuality`). Cửa sổ điều khiển có ô chọn màn hình máy HS (khi máy HS có từ 2 màn hình) và mức chất lượng (`controlQuality`). Ba mức (`StreamPresets`):

| Mức | Chiếu cả lớp | Điều khiển 1 máy |
|---|---|---|
| Tiết kiệm (`low`) | 1280 px, 5 khung/s, JPEG 25–55 | 1280 px, 5 khung/s, JPEG 25–60 |
| Cân bằng (`medium`, mặc định) | 1600 px, 10 khung/s, JPEG 30–65 | 1600 px, 10 khung/s, JPEG 30–75 |
| Mượt, nét (`high`) | 1920 px, 15 khung/s, JPEG 35–75 | 1920 px, 20 khung/s, JPEG 40–85 |

**Băng thông chiếu:** hình gửi unicast qua TLS tới từng máy, nên khi hình thay đổi liên tục (video, cuộn trang, rê chuột) băng thông = cỡ khung × số máy × khung/giây. Đo trên máy GV (2026-12-08): khung 1280 px ≈ 50–105 KB, 1600 px ≈ 90–150 KB, 1920 px ≈ 170–250 KB, cộng 1/3 vì base64. 40 máy ở mức Cân bằng cần khoảng 400–700 Mbps, mức Mượt trên 1,5 Gbps. Vì vậy Console giới hạn tổng băng thông chiếu ở **một nửa tốc độ card mạng máy GV** (tối đa 1 Gbps; không đọc được thì coi như 100 Mbps → 50 Mbps): sau mỗi khung, bộ chụp chờ đủ `cỡ khung × số máy / ngân sách` rồi mới chụp tiếp, nên khi nghẽn thì giảm khung/giây chứ không làm nghẽn cả mạng; chiếu máy HS thì Console giữ khung mới nhất và gửi khi tới lượt. Mỗi máy có hàng đợi một chỗ (`FrameFanout`): máy chậm chỉ nhận khung mới nhất, bộ chụp chỉ chờ 80% số máy. Khung được mã hóa một lần cho mọi máy. Khung không đổi thì không gửi; máy mới vào giữa buổi được gửi ngay khung gần nhất. Slide tĩnh gần như không tốn gì. Muốn mượt với 40 máy trên mạng 100 Mbps thì cần multicast/H.264 (chưa làm).

**Giới hạn đã biết của M2:**
- Ctrl+Alt+Del không chặn được từ chế độ người dùng. Khi bị khóa, HS vẫn mở được màn hình bảo mật, rồi khóa máy, đăng xuất hoặc mở Task Manager để tắt Agent (Agent chạy dưới tài khoản HS). Cần Helper (SYSTEM) giám sát và chạy lại Agent, ghi audit khi Agent bị tắt (M5).
- Điều khiển không chạm được cửa sổ chạy quyền admin (UIPI) và secure desktop (UAC, màn hình khóa); Console báo "màn hình khóa / UAC". Cần thành phần SYSTEM trên secure desktop (M5).
- Phím hệ thống của máy GV (Win, Alt+Tab, Ctrl+Alt+Del) do Windows máy GV xử lý, không gửi sang máy HS được.
- Luồng hình điều khiển là JPEG, khoảng 10 khung/s; đủ để hướng dẫn, chưa mượt như H.264.

## 10. M3: tắt/khởi động máy, lọc Internet, đổi IP/DNS, cài phần mềm

Tất cả là lệnh ký `helper.*`: Agent kiểm chữ ký rồi chuyển nguyên lệnh ký qua pipe, Helper (SYSTEM) kiểm lại lần nữa trước khi làm.

| Lệnh | Args | Tác dụng trên máy HS |
|---|---|---|
| `helper.power` | `PowerArgs { action: shutdown\|restart\|logoff\|cancel, delaySeconds=30, message? }` | `shutdown.exe /s` hoặc `/r` có đếm ngược và thông báo; `cancel` là `/a`; `logoff` gọi `WTSLogoffSession` cho phiên console. |
| `helper.web.policy` | `WebPolicyArgs { mode: off\|block-all\|blocklist\|allowlist, domains, leaseSeconds=180 }` | Ghi policy Chrome/Edge (`URLBlocklist`/`URLAllowlist`, tắt DoH) và Firefox (`WebsiteFilter`, tắt DoH). `block-all` thêm luật tường lửa `QLPM-WebBlock`/`QLPM-WebBlock6` chặn mọi địa chỉ công cộng (mạng LAN vẫn đi được). |
| `helper.net.config` | `NetConfigArgs { ipMode, address, prefixLength, gateway, dnsMode, dns, adapterMac?, revertSeconds=60 }` | Áp thử IP/DNS bằng `netsh` cho card mạng đang nối tới GV. Trả `changeId` trước rồi mới áp (1,5 s sau). |
| `helper.net.confirm` | `NetConfirmArgs { changeId }` | Giữ cấu hình mới. Không có lệnh này trước hạn thì Helper trả về cấu hình cũ. |
| `helper.deploy` | `DeployArgs { transferId, fileName, size, sha256, kind: msi\|exe, arguments?, allowUnsigned=false, timeoutMinutes=30 }` | Cài gói đã gửi qua `blob`. Trả `exitCode`, `rebootRequired`, `signer`. |

**Lọc web có hạn thuê:** chính sách chỉ sống `leaseSeconds` (mặc định 3 phút). Console gửi lại mỗi phút khi đang bật. Console tắt, rớt mạng hay hết giờ học thì Helper tự gỡ khi hết hạn, kể cả sau khi máy khởi động lại (trạng thái lưu ở `ProgramData\QLPM\state\web-policy.json`). Tên miền được chuẩn hóa (bỏ `http://`, đường dẫn, `www.`; tên tiếng Việt chuyển sang punycode).

**Đổi IP/DNS an toàn:** đổi IP làm Agent rớt kết nối. Console thử gửi `helper.net.confirm` mỗi 3 giây; lệnh chỉ tới được khi Agent đã kết nối lại bằng cấu hình mới. Đặt sai IP (máy không về được với GV) thì sau `revertSeconds` Helper tự hoàn tác. Nhiều máy một lúc chỉ được đổi DHCP hoặc DNS; IP tĩnh phải đặt từng máy.

**Cài phần mềm:**
1. Console tính SHA-256 của gói, gửi file tới từng máy bằng các gói `blob { transferId, offset, total, data }` (256 KB/gói, base64), mỗi máy một `transferId`.
2. Agent ghi nối tiếp vào `%TEMP%\QLPM-transfers\<transferId>.part`. Chỉ nhận gói đúng offset kế tiếp, tổng ≤ 1 GB, tối đa 2 file đang nhận; mất kết nối GV thì xóa file dở.
3. Console gửi lệnh ký `helper.deploy`. Agent chuyển cho Helper kèm đường dẫn file rồi xóa file sau khi Helper trả lời.
4. Helper không tin Agent: sao chép file vào `ProgramData\QLPM\deploy\<transferId>\` (ACL chỉ SYSTEM và Administrators), băm lại trên bản sao và so với `sha256` trong lệnh ký. Sau đó kiểm chữ ký Authenticode bằng `WinVerifyTrust` (không tra thu hồi qua mạng). Gói không ký bị từ chối trừ khi GV chọn `allowUnsigned`.
5. `.msi` chạy `msiexec /i <gói> /qn /norestart /l*v install.log <tham số>`. `.exe` chạy với đúng tham số GV nhập, GV phải tự biết tham số im lặng của bộ cài. Exit code 0, 3010 và 1641 là thành công (3010/1641: cần khởi động lại). Quá `timeoutMinutes` thì dừng cả cây tiến trình. Mỗi lúc một máy chỉ cài một gói.
6. Bộ cài chạy ngầm trong phiên của dịch vụ (session 0), không hiện lên màn hình nào, nên bộ cài kiểu bấm Next không thể cài: nó treo tới khi hết giờ. Console tự nhận diện NSIS, Inno Setup, WiX Burn, Squirrel, Advanced Installer và điền sẵn tham số im lặng; .exe không có tham số thì giới hạn mặc định rút còn 5 phút. Trong lúc cài, Console hiện thời gian đã chạy và có nút "Dừng cài" (lệnh ký `helper.deploy.cancel { transferId }`, trả `cancelled`).
7. Console cài thử trên một máy trước (mặc định bật); máy đó lỗi thì dừng, không cài các máy còn lại. Sau đó cài tối đa 5 máy cùng lúc. Audit ghi `deploy.start` (kèm SHA-256 và người ký), `deploy.result` từng máy, `deploy.done`.

**Cài có giao diện** (`DeployArgs.interactive = true`, cho bộ cài kiểu bấm Next): Helper chạy bộ cài quyền SYSTEM trên màn hình của người dùng đang đăng nhập (`CreateProcessAsUser` với token SYSTEM đổi session id, desktop `winsta0\default`). `.msi` chạy không có `/qn`. Không ai đăng nhập thì trả `no-user-session`. Console tự mở cửa sổ Điều khiển máy đó để GV bấm.

**Bộ phát input quyền SYSTEM** (`QLPM.Helper.exe --input-proxy`): Agent chạy quyền thường nên Windows (UIPI) chặn nó gửi chuột/phím vào cửa sổ quyền admin/SYSTEM và hộp UAC. Helper mở một tiến trình quyền SYSTEM trong phiên HS. Agent gửi lô sự kiện qua pipe `QLPM.InputProxy.s<session>`, bộ phát gọi `SendInput` trên desktop đang nhận input (kể cả desktop UAC).
- Bật khi: đang cài có giao diện (suốt lúc cài), hoặc GV bấm "🛡 Quyền SYSTEM" trong cửa sổ Điều khiển: lệnh ký `helper.input.elevate { leaseSeconds=60, lockLocalInput=true, stop }`, Console gia hạn mỗi 20s. Hết hạn thuê, đóng cửa sổ, cài xong hoặc Helper dừng thì bộ phát bị tắt.
- Khóa input HS (`lockLocalInput`, mặc định bật): hook `WH_KEYBOARD_LL`/`WH_MOUSE_LL` trong bộ phát bỏ mọi sự kiện thật và sự kiện do tiến trình quyền thấp hơn phát (`LLKHF_LOWER_IL_INJECTED`), chỉ input của chính bộ phát đi qua. Học sinh không bấm được cửa sổ bộ cài để mở hộp thoại Browse/Open (lối lên quyền SYSTEM).
- Bộ phát chỉ nhận kết nối từ đúng `Program Files\QLPM\Agent\QLPM.Agent.exe` cùng phiên; Agent chỉ gửi vào pipe có chủ sở hữu là SYSTEM (chống giả mạo tên pipe).

**Giới hạn đã biết của M3:**
- Lọc web dựa vào policy trình duyệt: trình duyệt không hỗ trợ policy (bản portable, trình duyệt lạ) hay VPN/proxy vẫn lọt, trừ chế độ `block-all` (tường lửa chặn theo địa chỉ). Firefox chỉ đọc policy khi khởi động lại.
- `allowlist` chỉ hiệu lực trên Chrome/Edge/Firefox; muốn chặn cứng phải kết hợp `block-all` với danh sách IP cho phép (chưa làm).
- Gói `.exe` không có tham số im lặng sẽ treo (chạy trong session 0, không ai bấm được) tới khi hết giờ.
- Bộ phát input SYSTEM tin Agent: trong lúc bật, một tiến trình chạy dưới tài khoản HS mà chèn được mã vào QLPM.Agent.exe thì cũng gửi được input quyền SYSTEM. Cần khóa riêng theo máy giữa GV và Helper để ký từng gói input (để sau).
- Khi màn hình UAC/Ctrl+Alt+Del hiện, hook khóa input không áp lên desktop bảo mật đó: HS bấm được hộp UAC trong lúc ấy.
- Chưa có gỡ cài đặt, chưa có kho gói dùng lại, file gửi riêng tới từng máy (chưa multicast).


## 11. M4: dạy học (giao/thu bài, thi trắc nghiệm, bình chọn, bài giảng/game)

Mọi lệnh vẫn là lệnh ký (mục 4). File đi theo gói `blob` như M3, theo cả hai chiều: Console → Agent (đề, bài giảng) và Agent → Console (bài nộp). Thông tin HS gửi lên (bài nộp, câu trả lời, dữ liệu bài giảng) không phải lệnh nên không ký; Console coi là dữ liệu không tin cậy và kiểm tra lại.

| Lệnh | Args | Tác dụng trên máy HS |
|---|---|---|
| `assignment.give` | `AssignmentArgs { id, title, instructions?, files[{transferId, name, size, sha256}], due?, maxSubmitMB=50, className?, roster?[{no, name}], reportNames=false }` | Kiểm SHA-256, kiểm đủ mọi file rồi mới chép vào `C:\QLPM\Bài tập\<tên bài> (<6 ký tự id>)`, hiện cửa sổ bài mới. Nhận lại cùng `id` thì dùng thư mục cũ: file còn nguyên không chép thêm, file HS đã sửa giữ nguyên và bản gốc thêm dưới tên "(2)". Một file sai thì không file nào vào thư mục. |
| `assignment.collect` | `CollectArgs { assignmentId, report=false }` | Nén cả thư mục bài thành `.zip` và nộp (`collected: true`). Có `report` mà không gửi được bài thì gửi `collect-report`. |
| `assignment.return-open` | `ReturnOpenArgs { assignmentId, title, className?, roster[{no, name}] }` | Mời chọn tên để xem kết quả. `roster` chỉ gồm các em đã có kết quả, không kèm điểm. Chỉ gửi tới máy có khả năng `assign3`. |
| `assignment.return-close` | `ReturnCloseArgs { assignmentId }` | Dừng nhận theo tên. |
| `assignment.update` | `AssignmentUpdateArgs { id, due?, closed }` | Đổi hạn và trạng thái nhận bài trên máy HS, chỉ để hiển thị. Chỉ gửi tới máy có khả năng `assign2`. |
| `quiz.start` | `QuizStartArgs { id, title, questions[{id, text, choices, multiple, points}], mode: exam\|poll, durationMinutes, shuffleQuestions, shuffleChoices, showScore }` | Mở cửa sổ làm bài. **Đề không có đáp án**; đáp án chỉ ở máy GV. |
| `quiz.stop` | `QuizStopArgs { id }` | Nộp ngay phần đã làm và đóng cửa sổ. |
| `lesson.open` | `LessonArgs { id, title, package{…}, entry="index.html", fullscreen }` | Giải nén gói, mở bằng WebView2. |
| `lesson.close` | `LessonCloseArgs { id }` | Đóng cửa sổ bài giảng. |

**Gói mới (không ký):**
- `submit` (Agent → Console): `{ assignmentId, submissionId, studentName, files[…], collected, skipped=0, workFiles?, submitters?[{name, no?}] }`, gửi sau các gói `blob` của bài nộp. `skipped` là số file không đọc được khi thu, `workFiles` là số file mới hoặc khác file GV giao. Console trả `submit-ack { submissionId, ok, error?, receipt? }`.
- `quiz-answer` (Agent → Console): `{ quizId, studentName, answers: { q1: [1], q2: [0,2] }, final }`. Chỉ số theo thứ tự gốc dù máy HS đã xáo. Gửi mỗi lần HS chọn (`final: false`, lưu tạm) và lần cuối (`final: true`). Console trả `quiz-ack { quizId, ok, score?, maxScore? }` cho lần cuối.
- `lesson-report` (Agent → Console): `{ lessonId, studentName, data }`, `data` là object JSON ≤ 4 KB, tối đa ~5 lần/giây.

**Giao bài, nộp bài:**
- Mỗi máy nhận file với `transferId` riêng; Console gửi tối đa 5 máy cùng lúc.
- HS nộp tối đa 20 file, tổng ≤ `maxSubmitMB` (GV chọn, ≤ 200 MB). Tên file phải an toàn (không đường dẫn, không tên thiết bị DOS); máy HS kiểm trước, Console kiểm lại.
- Console nhận file vào thư mục tạm của phiên (xóa khi máy rớt), kiểm SHA-256 từng file rồi chép vào `<thư mục bài nộp>\<bài>\<máy> - <tên HS> - <yyyyMMdd-HHmmss>\`. Nộp lại tạo thư mục mới, không ghi đè. Thư mục mặc định là `C:\QLPM\Bài nộp`, đổi được; không ghi được thì lưu tạm trên máy GV và vẫn trả mã kiểm tra (specs/005-thu-muc-bai-nop).
- **Mã kiểm tra** = 12 ký tự hex đầu của SHA-256(id bài + tên và SHA-256 từng file, xếp theo tên), dạng `AB12-CD34-EF56`. HS và GV cùng thấy; khi có tranh cãi "em nộp rồi", hai bên so mã. Audit ghi `assignment.submit` kèm SHA-256 từng file.
- Danh sách bài, bài nộp và trạng thái nhận bài từng máy lưu ở `%LocalAppData%\QLPM\assignments\<id>.json`, mở lại Console vẫn còn. File kèm chép vào `assignments\files\<id>\` trước khi gửi, nên GV sửa hay xóa file gốc không ảnh hưởng. Xóa bài thì JSON chuyển sang `assignments\deleted\`, bản chép file kèm bị xóa, thư mục bài nộp giữ nguyên.
- `collect-report` (Agent → Console, không ký, nằm sau bước kiểm máy đã duyệt): `{ assignmentId, error }`. Chỉ gửi khi lệnh thu có `report: true`, vì Console cũ ngắt kết nối khi gặp kiểu lạ. Console bỏ qua nếu máy đó không có yêu cầu thu đang chờ; mã lạ ghi thành `io-error`.
- `assignment-names` (Agent → Console, không ký, nằm sau bước kiểm máy đã duyệt): `{ assignmentId, names[{name, no?}] }`, một hoặc hai em. Gửi khi HS chọn tên và một lần sau mỗi lần kết nối, chỉ cho bài có `reportNames: true`. Console bỏ qua nếu máy không giữ bài đó.
- **Danh sách lớp**: `roster` tối đa 200 tên, chỉ có số thứ tự và họ tên, không có mã học sinh hay ngày sinh. Console chụp danh sách lúc giao, sửa lớp sau đó không đổi bài. Console khớp người nộp theo số thứ tự và tên, rồi theo tên khớp đúng một em; trùng tên mà không có số thì để ngoài danh sách cho GV gán tay. `submitters` sai trả `bad-submitters`.
- **Bài GV thu** đứng tên các em đã chọn tên trên máy mà chưa nộp; đều nộp rồi thì đứng tên tất cả.
- **Khả năng `assign2`** trong `hello.caps`: Agent hiểu `assignment.update`. Console gửi lệnh này sau khi đóng, mở lại, đặt hạn, và một lần khi máy vào lại phòng (cho các bài giao trong 24 giờ), để máy vừa mất mạng không giữ trạng thái đóng cũ.
- **Giao tiếp**: gửi lại `assignment.give` cùng `id` cho máy trực tuyến chưa nhận được hoặc mới vào phòng. Không gửi lại máy đã nhận.
- **Trả bài đã chấm** (khả năng `assign3`): kết quả đi bằng thông điệp thường, không bằng lệnh ký, vì lệnh ký ghi nguyên nội dung vào nhật ký. Console gửi file đã chữa bằng `blob` rồi `assignment-result { deliveryId, assignmentId, title, className?, items[1..2]{names[1..2], score?, comment?, files[≤5]} }`. Agent kiểm giới hạn, kích thước, SHA-256 rồi trả `assignment-result-ack { deliveryId, ok, error? }`. Quá 60 giây không trả lời là lỗi `timeout`. Máy chưa có `assign3` không nhận gói nào.
- **Nhận kết quả theo tên**: Agent gửi `return-pick { assignmentId, nos[≤2] }` (rỗng là bỏ chọn), Console trả `return-state { assignmentId, mine, taken, error? }` với mã `closed`, `taken`, `not-in-roster`, `too-many`, `send-failed`. Mỗi tên chỉ ở một máy. `return-pick` và `assignment-result-ack` nằm sau bước kiểm máy đã duyệt. Phiên nằm trong bộ nhớ Console, đóng Console thì hết.
- **Trên máy HS** điểm và nhận xét chỉ ở trong bộ nhớ. File đã chữa nằm ở thư mục tạm `QLPM-results`, xóa khi đóng cửa sổ, khi có kết quả khác và khi Agent khởi động.
- **Đóng nhận bài**: Console từ chối bài tự nộp bằng mã `assignment-closed` (máy chưa có `assign2` thì nhận `unknown-assignment`, để hiện đúng câu "giáo viên không còn nhận bài này"), nhưng vẫn nhận bài GV thu nếu đã gửi `assignment.collect` cho máy đó trong 10 phút gần nhất. Bài bật tự đóng thì đóng sau hạn 30 giây, theo giờ máy GV.
- **Hết giờ**: Console gửi `message.show` tới máy đã nhận mà chưa nộp, mỗi hạn một lần, bỏ máy đang thi. Nộp sau hạn được đánh dấu nộp muộn theo giờ máy GV nhận.

**Thi trắc nghiệm:**
- Soạn đề bằng văn bản (dán từ Word hoặc mở `.txt`): dòng câu hỏi (`Câu 1:`, `1.`, `1)` hoặc câu thường), rồi `A.` `B.` … mỗi dòng một lựa chọn, `*` trước đáp án đúng. Nhiều `*` là câu chọn nhiều đáp án. `(2 điểm)` trong câu hỏi đặt điểm.
- Chấm trên Console: câu phải đúng hoàn toàn mới được điểm. Console bỏ câu trả lời lạ (id lạ, chỉ số ngoài phạm vi, chọn nhiều ở câu một đáp án).
- Đã nộp (`final`) thì không sửa được. Sau khi GV kết thúc, Console chỉ nhận bài nộp cuối.
- Máy HS tự nộp khi hết giờ; Console tự gửi `quiz.stop` sau giờ thi + 30 giây. Mất mạng lúc nộp thì máy HS giữ bài và gửi lại khi kết nối lại.
- Kết quả lưu ở `%LocalAppData%\QLPM\quizzes\`, xuất CSV UTF-8 có BOM (Excel đọc đúng tiếng Việt): máy, tên, điểm, số câu đúng, đáp án từng câu.

**Thi theo ca (thêm ngày 2026-12-21):** phòng máy không đủ chỗ cho cả lớp nên một lớp thi nhiều ca, kết quả gộp thành một *kỳ thi* (`runId`: cùng đề, cùng lớp). Mỗi ca là một bài thi riêng (mã bài riêng, file riêng trong `quizzes\`) có thêm `runId`, `session` (số ca), lớp, danh sách tên, `joined` (máy → tên HS đã chọn), `inLobby`, `extraMinutes`.
1. GV bấm **Mở ca thi**: Console tạo ca ở phòng chờ, gửi lệnh ký `quiz.lobby` `{id, title, className, roster, allowOther, durationMinutes, questionCount, session}` tới các máy. `roster` là HS của lớp chưa nộp bài ở các ca trước (≤ 200 tên). Chưa gửi đề, chưa tính giờ.
2. HS bấm tên mình: Agent gửi `quiz-join` `{quizId, studentName}` (`null` = chọn lại). Console nhận khi tên có trong `roster` (so khớp bỏ khoảng trắng thừa, không phân biệt hoa thường, Unicode dựng sẵn/tổ hợp như nhau) hoặc GV cho tự gõ tên (2–80 ký tự), và chưa máy nào giữ tên đó. Trả `quiz-lobby` `{quizId, joined, taken, error}` cho máy đó; mỗi lần phòng chờ đổi thì gửi `quiz-lobby` cho mọi máy còn chờ để tên đã chọn hiện xám. Lỗi: `taken`, `not-in-roster`, `bad-name`, `not-invited`, `started`, `closed`.
3. GV bấm **Bắt đầu tính giờ**: `quiz.start` chỉ tới máy đã chọn tên; giờ bắt đầu tính từ lúc này. Máy HS hiện tên đã chọn, không sửa được; Console ghi bài nộp theo tên đã chọn, bỏ tên máy HS gửi. Bài gửi khi ca còn ở phòng chờ bị từ chối (`not-started`). Máy vào sau gửi `quiz.start` với `elapsedSeconds` = thời gian ca đã chạy (máy HS lùi giờ bắt đầu tương ứng, hết giờ cùng cả ca), kèm `quiz.extend` nếu đã cộng giờ và `quiz.pause` nếu đang tạm dừng.
4. **+5 phút**: lệnh ký `quiz.extend` `{id, extraMinutes}`, là *tổng* phút cộng thêm (gửi lại không cộng dồn), tối đa 120. Máy HS lùi hạn nộp, Console lùi giờ tự thu bài.
5. Thu bài: `quiz.stop` tới máy đang làm và máy còn ở phòng chờ (đóng danh sách tên). **Hủy ca** (chỉ khi chưa bắt đầu): `quiz.stop` rồi xóa ca. **Mở ca tiếp theo** giữ đề, lớp, tùy chọn; danh sách tên bỏ HS đã nộp ở các ca trước (HS ca trước không nộp được thì vẫn còn tên).
- Kết quả kỳ thi: mỗi HS của lớp một dòng (chưa thi cũng có), thêm HS ngoài danh sách. HS có bài ở nhiều ca thì lấy bài đã nộp, ca sau nhất. Xuất `.xlsx`: trang Bảng điểm (điểm từng phần TN / Đ/S / TL ngắn, thang 10, vi phạm) và mỗi ca một trang đáp án.
- Agent cần khả năng `quiz3` (bản Học sinh mới). Máy chưa có thì Console ghi chú "cần cài lại" và bỏ qua máy đó.

**Phòng thi đầy đủ (thêm ngày 2026-12-21, cùng PR):**
- **Vào trễ**: HS chọn tên trong `lateLimitMinutes` (mặc định 10) phút đầu thì tự vào thi; quá giới hạn thì chờ GV bấm **Đưa HS vào thi**. Hộp thoại này liệt kê máy trực tuyến và máy đã ở trong ca; GV tick máy, gán tên (tùy chọn). Có tên: máy vào thi ngay với tên đó (gửi `quiz.lobby` nếu cần rồi `quiz.start`). Trống: máy hiện danh sách tên. GV đưa vào thì không giới hạn thời gian. Bảng giám sát ghi nhãn "Vào trễ", "GV đưa vào", "Vào lại", "Đổi từ máy …".
- **Đổi máy**: gán tên của HS đang làm ở máy khác (máy hỏng, mất mạng) → Console ghi `transferred[máy cũ] = máy mới`, gửi `quiz.stop` tới máy cũ, từ chối bài từ máy cũ (`transferred`), bỏ máy cũ khỏi bảng điểm. Máy mới nhận lại các câu đã lưu tạm từ máy cũ (`answers`, `texts` trong `quiz.start`) và giữ nguyên mã đề. HS đã nộp thì không đổi được.
- **Vào lại**: máy đã nhận đề mà chưa nộp (Agent khởi động lại, mất bài) → gửi lại `quiz.start` với `elapsedSeconds` và các câu đã lưu tạm.
- **Nối lại**: mỗi lần máy có phiên mới đã duyệt, Console đối chiếu với các ca đang mở và tự gửi lại: `quiz.lobby` nếu còn ở phòng chờ, `quiz.start` nếu đang thi mà chưa nộp, `quiz.stop` nếu ca đã thu bài, đã hủy hoặc HS đã chuyển sang máy khác. Console mở lại giữa giờ thi cũng làm như vậy.
- **Trường tùy chọn của `quiz.start`** cho máy vào sau: `extraMinutes` (0–120), `pausedSeconds` (0–43200), `paused`, `studentName`, `answers`, `texts`. Agent bản cũ bỏ qua, nên Console vẫn gửi kèm `quiz.extend` và `quiz.pause`.
- **Bài từ máy ngoài ca** bị từ chối bằng `not-invited`.
- **Tạm dừng**: lệnh ký `quiz.pause { id, paused, pausedSeconds }` (`pausedSeconds` = tổng giây đã dừng trước đó, 0–43200). Máy HS che đề, dừng đồng hồ, không tự nộp khi đang dừng. Hết giờ = bắt đầu + thời lượng + cộng thêm + tổng thời gian dừng. Thu bài khi đang dừng thì Console bỏ dừng trước rồi mới `quiz.stop`.
- **Mã đề**: `variantMode` = `student` (mỗi HS một đề trộn riêng, `seed` = băm(id ca, tên HS) nên nối lại hay đổi máy vẫn đúng thứ tự cũ), `codes` (2–8 mã 101, 102, … chia vòng theo thứ tự máy; `quiz.start` có `code` và `seed` = băm(runId, mã) để cùng mã cùng cách trộn giữa các ca) hoặc `none` (không trộn). Đảo câu / đảo phương án vẫn theo hai ô tick; điểm chấm theo chỉ số gốc nên không phụ thuộc mã.
- **Chống quay/chụp màn hình**: `quiz.start.noCapture` → máy HS gọi `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` cho cửa sổ thi. Ảnh màn hình gửi về GV cũng thấy cửa sổ thi màu đen (giới hạn của Windows). Khóa phím / đóng trình duyệt / ngắt Internet dùng chế độ thi nghiêm ngặt sẵn có: tick ô nào cũng bật cả gói.
- **Điểm và bài chữa**: gói `quiz-review { quizId, title, mode, score, maxScore, items[{number, text, part, choices, given, correct, got, points, answer?, explanation?, kind?, image?}] }` (Console → Agent, không ký, chỉ chứa bài của chính HS đó). Câu, phương án và chữ A, B, C theo đúng thứ tự máy HS đã hiện (tính lại từ `seed`); ca của bản cũ không có `seed` thì theo đề gốc. `mode`: `score` (chỉ điểm), `marks` (đúng/sai, không lộ đáp án), `answers` (thêm đáp án), `full` (thêm lời giải từ Thư viện đề). Gửi ngay sau khi nộp (`reviewTime = submit`) hoặc khi GV bấm **Công bố điểm** / **Mở bài chữa** (`publish`). Nút Mở bài chữa khi ca chưa thu bài có cảnh báo nhắc đáp án.
- **Thi lại** (`allowRetake`): HS đã nộp vẫn có tên ở ca sau. Điểm kỳ thi lấy theo `retakePolicy`: `best` (cao nhất), `last` (lần cuối), `first` (lần đầu).
- **Thống kê & xếp hạng**: gộp mọi ca (tùy chọn gộp các lớp thi cùng đề), thang 10. Xếp hạng: điểm giảm dần, cùng điểm thì làm nhanh hơn (thời gian làm trừ lúc tạm dừng) xếp trên, cùng cả hai thì đồng hạng. Hạng 1–3 có danh hiệu nếu ≥ 5 điểm; ≥ mức tuyên dương (mặc định 8) có ⭐. Xếp loại: Xuất sắc ≥ 9, Giỏi 8–9, Khá 6,5–8, Đạt 5–6,5, Cần cố gắng < 5. Chiếu toàn màn hình (F11, ẩn điểm), lưu PNG, xuất Excel, in.
- **Phân tích câu**: tỉ lệ đúng từng câu, điểm TB, phương án sai nhiều nhất, gộp các ca. Có trong tab Lịch sử và trang "Phân tích câu" của file Excel.
- **Tiến bộ HS**: kỳ thi có `saveProgress` vào ma trận điểm của lớp (HS × kỳ thi). Xu hướng = TB 2 lần gần nhất − TB các lần trước.

**Bình chọn nhanh:** `mode: poll`, đúng một câu, không đáp án, không giờ. Console hiện số lượt chọn từng phương án (biểu đồ chữ), cập nhật mỗi giây.

**Bài giảng / game HTML:**
- Gói là `.html` hoặc `.zip` (≤ 300 MB). Máy HS giải nén vào `%LocalAppData%\QLPM\lessons\<id>`. Chặn zip-slip (`..`, đường dẫn tuyệt đối), tối đa 5000 file, 1 GB sau giải nén. Không thấy `entry` thì tìm `index.html` nông nhất.
- Mở bằng WebView2 với tên miền ảo `https://lesson.qlpm/` ánh xạ vào thư mục đó (`SetVirtualHostNameToFolderMapping`): không mở cổng mạng nào trên máy HS hay GV. Chặn điều hướng sang tên miền khác, cửa sổ mới, DevTools, menu chuột phải.
- Trang có `qlpm.student` (tên HS) và `qlpm.report(obj)` để gửi kết quả về GV. Mẫu: `samples/lessons/game-toan.html`.

**Giới hạn đã biết của M4:**
- Thi trắc nghiệm không chống gian lận mạnh: HS vẫn Alt+Tab, mở tài liệu khác. Kết hợp lọc Internet (M3) và xem màn hình (M1). Chưa có chế độ khóa máy chỉ còn cửa sổ thi.
- Đồng hồ thi chạy trên máy HS. Console chặn bằng `quiz.stop` khi hết giờ nhưng không từ chối bài nộp cuối đến trễ.
- Bài giảng cần Microsoft Edge WebView2 Runtime (có sẵn trên Windows 11; Windows 10 cần cài). Thiếu thì máy HS báo `{"error":"no-webview2"}` về GV.
- Chưa có ngân hàng câu hỏi, câu hỏi tự luận, hình ảnh trong câu hỏi.


## 12. Xác thực máy HS, nhật ký không xóa được, minh bạch (2026-12-08)

### Khóa máy và duyệt một lần

- Helper (SYSTEM) tạo một cặp khóa ECDSA P-256 cho máy ở lần chạy đầu: `%ProgramData%\QLPM\machine-key.bin`, mã hóa DPAPI cấp máy, ACL chỉ SYSTEM và Administrators (bỏ thừa kế). Agent chạy dưới tài khoản HS **không đọc được** khóa này.
- `welcome` có thêm `authNonce` (32 byte ngẫu nhiên, base64). Agent mới trả ngay `machine-auth { publicKey, signature }`, hoặc `{ error }` khi không ký được. Agent cũ bỏ qua `authNonce` và gửi heartbeat như trước.
- Agent nhờ Helper ký qua pipe: `{op:"auth", auth:{nonce, roomId, teacherFingerprint, machineName}}`. Helper chỉ ký khi vân tay GV, phòng và tên máy **khớp `student.json` và tên máy thật**. Chữ ký phủ `"QLPM-MACHINE-v1
" + nonce + "
" + vân tay GV + "
" + phòng + "
" + tên máy` (chữ hoa). Nonce chỉ đi trong kênh TLS mà Agent đã pin vân tay GV, nên không ai lấy được chữ ký cho phiên của mình trừ khi ngồi tại chính máy đó.
- `StudentInfo.authStatus`: `verified`, `failed` (chữ ký sai), `unsupported` (Agent cũ), `unavailable:<lý do>` (Helper không chạy, chưa có khóa…). `ping` của Helper trả thêm `machineKey` (vân tay) để cửa sổ HS hiện cho GV so.
- Danh sách phòng (`rooms\{phòng}.json`) lưu thêm `machineKey` = vân tay đã duyệt. Mức tin cậy (`MachineTrust`): **Trusted** (đã duyệt, đúng khóa), **NewMachine** (chưa duyệt), **KeyMismatch** (tên máy đã duyệt nhưng khóa khác hoặc chữ ký sai: có thể máy giả mạo tên, hoặc máy vừa cài lại), **Unverified** (không chứng minh được khóa mà phòng bắt buộc xác thực).
- Duyệt máy pin khóa của phiên đang kết nối. Máy đã duyệt từ trước khi có tính năng này được pin tự động ở lần xác thực đầu. Máy chưa xác thực được chỉ được duyệt **tạm** cho lần kết nối đó. Máy KeyMismatch không ghi đè IP/MAC của máy thật trong danh sách; duyệt lại (sau khi GV xác nhận máy đã cài lại) sẽ pin khóa mới.
- Cài đặt Console "Bắt buộc xác thực khóa máy" (`teacher.json: requireMachineAuth`, mặc định bật). Tắt thì máy đã duyệt nhưng chưa pin khóa được tin theo tên máy như cũ (chỉ dùng khi thử với máy không có Helper).
- **Kiểm ở cả lõi:** `TeacherServer.Authorize` chặn lệnh tới máy không tin (`not-approved`) và bỏ mọi dữ liệu máy đó gửi lên (bài nộp, bài thi, bài giảng, blob). Ảnh màn hình chỉ bắt đầu sau khi duyệt.

### Nhật ký GV không xóa âm thầm được (nhân chứng trên máy HS)

- Console ghi dòng `command.issued` **trước** khi ký, rồi gắn `auditSeq`, `auditHash` của chính dòng đó vào `CommandBody`. Chữ ký phủ cả hai trường.
- Mỗi lệnh đã verify, Agent chuyển cho Helper `{op:"witness", command}`. Helper verify chữ ký lần nữa, ghi một dòng vào `%ProgramData%\QLPM\logs\teacher-commands.jsonl` (thời điểm, id, loại lệnh, mốc) và giữ mốc lớn nhất theo từng vân tay GV ở `state\audit-witness.json`. Mốc chỉ tăng. HS đọc được file nhưng không sửa/xóa được; GV không có lệnh nào xóa file này.
- `hello` có thêm `auditWitness {seq, hash}` (Agent hỏi Helper bằng `witness-get`). Console đối chiếu với nhật ký trên đĩa: mốc vượt quá dòng cuối → **Truncated** (đuôi hoặc cả file đã bị xóa); cùng seq mà khác hash → **Rewritten** (đã sửa rồi tính lại chuỗi). Console ghi `audit.tamper`, ghi log lỗi và hiện cảnh báo. Lúc mở, Console cũng chạy `AuditLog.Verify` và ghi `audit.broken` nếu chuỗi gãy.
- Đổi khóa GV (mục cập nhật sau) sẽ chuyển mốc của khóa cũ sang khóa mới (`AuditWitnessStore.Carry`), để không "làm mới" nhật ký bằng cách đổi khóa.

### Minh bạch cho học sinh

- Agent giữ lịch sử mọi lần GV xem ảnh thu nhỏ, xem chi tiết, điều khiển, hay chiếu màn hình HS cho cả lớp (giờ bắt đầu–kết thúc), ghi thêm ra `%LocalAppData%\QLPM\monitoring.jsonl`. Cửa sổ QLPM của HS có thẻ "Giáo viên đã xem / điều khiển máy này" và hiện vân tay khóa máy.
- Các dải chỉ báo cũ (đỏ: đang xem; cam: đang điều khiển; chiếu cho lớp) giữ nguyên.

### Giới hạn còn lại

- Ai có quyền Administrator trên máy HS thì đọc được khóa máy. Tiền đề vẫn là HS dùng tài khoản thường.
- Helper ký thách thức cho mọi tiến trình trong máy gọi đúng pipe (không kiểm tiến trình gọi là QLPM.Agent.exe). Hệ quả chỉ là "giả làm chính máy này" khi đang ngồi tại máy này, nên chấp nhận.
- Nhân chứng chỉ có ở máy đã nhận ít nhất một lệnh có mốc và còn kết nối lại về sau. GV xóa nhật ký rồi không bao giờ bật lại Console thì không ai báo; nhưng bản ghi trên các máy HS vẫn còn để đối chiếu.
- GV là admin máy mình nên vẫn sửa được nhật ký; điều làm được là **không sửa/xóa âm thầm**: lần kết nối sau sẽ lộ.

## 13. Chiếu màn hình GV bằng H.264 + multicast (2026-12-08)

**Bắt tay:** `hello.caps` liệt kê khả năng của Agent: `h264` (máy có bộ giải nén H.264 của Media Foundation), `mcast` (nhận được multicast). Agent cũ không gửi `caps` nên vẫn nhận JPEG như §9. Console chỉ dùng H.264 khi máy GV có bộ nén (`teacher.json` → `presentCodec`: `auto` mặc định, `jpeg` để tắt).

**Lệnh:** `present.start` thêm hai trường:

| Trường | Ý nghĩa |
|---|---|
| `codec` | `"h264"`; bỏ trống = JPEG như cũ. Giá trị khác bị Agent từ chối (`bad-codec`). |
| `multicast` | `{ group, port, key, salt }` (base64): nhóm IPv4 224.0.0.0/4, khóa AES-256-GCM và salt 4 byte **mới cho mỗi buổi chiếu**. Bỏ trống = chỉ nhận qua TLS. Nhóm ngoài dải multicast bị từ chối (`bad-group`). |

Khóa đi trong lệnh đã ký, qua kênh TLS, nên chỉ máy đã xác thực mới giải mã được luồng. Lưu ý: args của lệnh nằm trong nhật ký GV (§6, §12), nên khóa của buổi chiếu đã kết thúc cũng nằm ở đó. Khóa chỉ dùng cho một buổi nên lộ khóa cũ không giải mã được buổi mới.

**Nén:** Console nén **một lần** (Media Foundation, Baseline, độ trễ thấp, khung khóa mỗi 3 giây và khi có máy xin) rồi gửi một lần cho cả lớp. Bitrate theo mức chất lượng: thấp 1,5 Mbit/s, vừa 3 Mbit/s, cao 6 Mbit/s. Khung khóa mang kèm SPS/PPS. Màn hình đứng yên vẫn gửi khung nhịp mỗi 500 ms để máy mới vào có hình.

**Gói multicast (UDP, mặc định `239.255.77.77:47745`, TTL 1):** mỗi khung cắt thành các gói ≤ 1200 byte. Phần đầu 24 byte (magic `QV`, phiên bản, cờ khung khóa, thẻ luồng 4 byte, số khung, chỉ số/tổng số mảnh, rộng/cao) không mã hóa nhưng là AAD của AES-GCM. Phần thân là mảnh khung đã mã hóa kèm tag 16 byte. Nonce = salt ‖ số khung ‖ chỉ số mảnh, không lặp trong một buổi. Gói sai khóa, bị sửa hay thuộc luồng khác đều bị bỏ.

**Dự phòng unicast:** Agent không nhận được khung multicast nào trong 3 giây (switch chặn, khác VLAN, IGMP snooping không có querier, tường lửa) thì gửi `present-fb { stream, unicast: true }`. Console chuyển máy đó sang nhận `vframe { stream, seq, key, w, h, data }` qua TLS: cùng khung đã nén, không nén lại. Máy chậm bị bỏ khung như §9.

**Mất gói:** Agent bỏ khung trùng (nhận cả multicast lẫn TLS) theo `seq`. Thấy hụt `seq` thì đợi khung khóa tiếp theo và gửi `present-fb { keyRequest: true }`. Console phục vụ tối đa 1 yêu cầu khung khóa mỗi giây.

**Giới hạn (nói thẳng):**
- Multicast chỉ chạy trong cùng VLAN/LAN, và switch phải chuyển multicast. Switch có IGMP snooping nhưng không có querier có thể chặn sau vài phút. Khi đó máy tự rơi về TLS: vẫn có hình nhưng băng thông lại nhân theo số máy.
- Không có FEC. Mất gói làm hỏng khung tới khung khóa kế tiếp (tối đa khoảng 1 giây sau khi xin).
- Windows bản N/KN thiếu Media Feature Pack thì không có H.264. Máy GV như vậy tự chiếu JPEG, máy HS như vậy không báo `h264` nên nhận JPEG.
- Nén bằng phần mềm (MFT đồng bộ) và chuyển màu NV12 trên CPU: màn hình 1080p ở mức cao tốn CPU máy GV đáng kể. Chưa dùng bộ nén phần cứng (NVENC/QuickSync).
- Chiếu màn hình một HS cho cả lớp và phiên xem/điều khiển vẫn dùng JPEG.

## 14. Thi nghiêm ngặt (2026-12-08)

**Lệnh:** `quiz.start` (§11) thêm `lockdown` (chỉ với `mode: "exam"`, bình chọn mà có `lockdown` thì Agent trả `bad-lockdown`):

| Trường | Mặc định | Ý nghĩa |
|---|---|---|
| `blockKeys` | true | Hook bàn phím mức thấp nuốt Win, Menu, PrintScreen, Alt+Tab, Alt+Esc, Alt+F4, Ctrl+Esc, Ctrl+Shift+Esc. |
| `closeApps` | true | Mỗi giây đóng các tiến trình trong phiên HS có tên trong danh sách cấm: trình duyệt (có Cốc Cốc), chat (Zalo, Telegram, Discord, Teams…), điều khiển từ xa (TeamViewer, AnyDesk, UltraViewer…), ứng dụng AI, Task Manager, công cụ chụp màn hình. |
| `blockWeb` | true | Console đặt `helper.web.policy` `block-all` cho cả phòng đến khi thu bài, rồi trả lại chính sách GV đặt trước đó. |
| `clearClipboard` | true | Xóa clipboard khi vào thi và mỗi lần HS bị kéo về cửa sổ thi. |
| `coverOtherScreens` | true | Che màn hình phụ bằng cửa sổ tối luôn trên cùng. |
| `extraBlockedApps` / `allowedApps` | — | GV thêm / bỏ tên tiến trình (≤ 50, không có `.exe`). Không thể thêm tiến trình Windows hay QLPM (`protected-app`). |

Cửa sổ thi luôn trên cùng, phủ toàn màn hình, không thu nhỏ hay đóng được (đến khi nộp bài). Mỗi giây Agent kiểm tra cửa sổ đang ở trên cùng. Nếu thuộc tiến trình khác, Agent kéo cửa sổ thi lên lại và báo GV.

**Agent → Console:** `exam-event { quizId, kind, detail, count, at }`. Các `kind`: `lockdown-on`, `lockdown-failed`, `lockdown-off`, `focus-lost`, `app-closed`, `app-not-closed`, `key-blocked`, `virtual-machine`, `remote-session`, `helper-missing`. Console tự ghi thêm `disconnected` khi máy mất kết nối giữa giờ thi. Sự kiện lặp (cùng loại và chi tiết) trong 15 giây được gộp thành một tin có `count`. Mất mạng thì Agent giữ tối đa 500 tin và gửi khi kết nối lại.

**Console:** chỉ nhận sự kiện của máy đã duyệt và có trong danh sách dự thi, tối đa 500 sự kiện mỗi máy cho mỗi bài. Lệch giờ quá ±5 phút thì lấy giờ máy GV. Sự kiện được lưu trong bài thi. Mỗi vi phạm còn được ghi `exam.violation` vào nhật ký GV có chuỗi băm (§6, §12). Cửa sổ theo dõi hiện huy hiệu đỏ "N vi phạm" trên từng máy. File CSV có thêm cột "Vi phạm" và "Chi tiết vi phạm".

**Không chống được (nói thẳng):**
- Điện thoại, máy thứ hai, tài liệu giấy, nhìn bài bạn. Giám thị vẫn cần thiết.
- Ctrl+Alt+Del và Win+L do Windows xử lý trước mọi hook. HS vẫn vào được màn hình bảo mật hoặc khóa máy. Từ §16: các lựa chọn trên màn hình Ctrl+Alt+Del và Win+L bị bỏ trong giờ thi, và GV được báo `secure-desktop`.
- Ứng dụng chạy quyền admin không đóng được từ phiên HS: chỉ báo `app-not-closed`. HS có quyền admin trên máy có thể tắt Agent; GV sẽ thấy `disconnected`.
- Danh sách cấm dựa trên tên tiến trình: đổi tên file `.exe` là lọt. Trình duyệt lạ (portable) cũng lọt, nhưng Internet đã bị chặn ở tầng tường lửa (`blockWeb`), nên lọt tên cũng không vào mạng được, trừ trang trong mạng nội bộ.
- Máy ảo và Remote Desktop chỉ được phát hiện rồi báo, không bị chặn.

## 15. Cập nhật QLPM có kiểm chữ ký; đổi, xuất, nhập khóa GV (2026-12-08)

### Cập nhật QLPM Học sinh

**Lệnh:** `helper.deploy` (§10) với `agentUpdate: true` (và tùy chọn `allowDowngrade`). File gửi trước qua `blob` như gói thường. Điều kiện của lệnh: chỉ `.exe`, không `allowUnsigned`, không `interactive`, không `arguments` (sai thì `unsigned-update` / `bad-arguments`).

**Helper kiểm, theo thứ tự:**
1. Chép vào thư mục chỉ SYSTEM/Admin ghi được (`%ProgramData%\QLPM\deploy\update-<id>`), băm lại, so SHA-256 trong lệnh ký.
2. WinVerifyTrust: chữ ký phải nguyên vẹn. Chấp nhận chuỗi chứng chỉ chưa được Windows tin (`untrusted-root`, tức chứng chỉ tự ký), vì điều kiện thật là bước 3. Không có chữ ký, chữ ký hỏng (`bad-digest`), hết hạn, bị cấm thì từ chối.
3. Vân tay khóa công khai (SHA-256 SPKI) của người ký phải là một **người ký đã pin**: người ký của chính `QLPM.Helper.exe` đang chạy, hoặc một vân tay trong `updatePublishers` của `student.json`. Chứng chỉ của một CA thương mại hợp lệ nhưng không phải của QLPM cũng bị từ chối (`untrusted-publisher`). Helper chưa ký và không có `updatePublishers` thì không nhận cập nhật nào (`no-publisher`).
4. Tên sản phẩm trong thông tin phiên bản phải là `QLPM Học sinh` (`not-qlpm-student`), phiên bản phải mới hơn bản đang cài (`same-version`, `downgrade`), trừ khi GV bật `allowDowngrade`.
5. Trả kết quả `{ scheduled, from, to, signer, selfSigned }`, sau 3 giây chạy bộ cài tách rời với tham số cố định `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=…`. Bộ cài dừng Agent và Helper, chép file, giữ `student.json` (cả các trường dưới đây), chạy lại dịch vụ và Agent. Thư mục `update-*` được dọn ở lần Helper khởi động sau.

**`student.json` thêm (đều không bắt buộc):** `updatePublishers` (≤ 8 vân tay), `nextTeacherFingerprint`, `previousTeacherFingerprint`. Bộ cài (`student-setup.ps1`) giữ các trường này khi cài lại hoặc nâng cấp.

**Ký bản phát hành:** `installer\build-installers.ps1 -CertThumbprint <sha1> [-TimestampUrl …]` ký mọi `QLPM.*.exe` và cả file cài bằng signtool. Thử nghiệm: `tools\new-dev-codesign-cert.ps1` tạo chứng chỉ tự ký trong `CurrentUser\My`. Máy HS cài bản ký bằng chứng chỉ đó sẽ nhận bản cập nhật ký cùng chứng chỉ.

**Không bảo vệ được (nói thẳng):**
- Gốc tin cậy vẫn là khóa GV: `helper.deploy` thường với `allowUnsigned` đã cho GV chạy bất kỳ gói nào quyền SYSTEM. Pin người ký chặn gói QLPM giả hoặc bị sửa, chặn hạ phiên bản, chặn nhầm file; nó không chặn được người có khóa GV.
- Mất khóa riêng của chứng chỉ ký mã thì phải đổi người ký: cài bản mới ký bằng chứng chỉ mới cần `updatePublishers` có vân tay mới (thêm vào `student.json` rồi cài lại), vì chưa có lệnh đổi người ký qua mạng.
- Chứng chỉ tự ký làm Windows SmartScreen cảnh báo khi chạy file cài bằng tay. Hết cảnh báo cần chứng chỉ ký mã mua từ CA (OV/EV).
- Bản QLPM cài trước mục này không hiểu `agentUpdate`: lần đầu lên bản có mục này phải cài tay (hoặc `helper.deploy` thường).

### Đổi khóa GV qua mạng (hai bước)

1. **`helper.trust.rotate { newFingerprint }`**, ký bằng khóa hiện tại. Helper ghi `nextTeacherFingerprint` vào `student.json`. Agent chỉ tin thêm khóa mới khi Helper trả OK. Từ đây máy tin **cả hai** khóa: lệnh, TLS máy chủ, gói dò phòng, ký thách thức xác thực máy.
2. GV bấm **Hoàn tất**: Console lưu khóa mới làm khóa chính (khóa cũ cất vào `teacher-identity.<vân tay>.<giờ>.bak`, vẫn mã hóa DPAPI) và mở lại phòng. Agent kết nối được máy chủ có vân tay = khóa mới thì thôi tin khóa cũ (trong bộ nhớ). Helper thôi tin khóa cũ ở lệnh đầu tiên ký hợp lệ bằng khóa mới (`teacherFingerprint` ← khóa mới, `previousTeacherFingerprint` ← khóa cũ). Console gửi `helper.status` cho mỗi máy vào phòng để việc này xảy ra ngay.

Console lưu lần đổi khóa dở trong `key-rotation.json` (khóa mới chờ ở `teacher-identity.next.bin`). Máy bật lên giữa chừng tự nhận khóa mới khi vào phòng. Giao diện đếm số máy đã nhận theo từng phòng.

**Xuất/nhập khóa:** `.pfx` mật khẩu ≥ 10 ký tự, PBES2 AES-256 + SHA-256. Nhập khóa dùng khi chuyển sang máy GV khác: máy HS không cần cài lại vì vân tay không đổi.

**Hạn chế:**
- Máy tắt suốt quá trình, hoặc thuộc phòng không được mở trong lúc đổi, không nhận được khóa mới. Sau Hoàn tất, các máy đó phải cài lại `student.json` mới.
- Một khóa GV dùng cho mọi phòng. Đổi khóa là đổi cho tất cả: mở lần lượt từng phòng trước khi Hoàn tất.
- Đến khi Helper thấy lệnh ký bằng khóa mới, khóa cũ vẫn ra lệnh được. Nếu đổi khóa vì khóa cũ bị lộ, hãy Hoàn tất sớm và cho mọi máy vào phòng ngay.
- File `.pfx` và mật khẩu là toàn quyền với mọi máy tin khóa đó. Không có thu hồi từ xa ngoài cách đổi khóa.

## 16. Màn hình bảo mật: UAC, màn hình khóa, Ctrl+Alt+Del (2026-12-08; bỏ gửi Ctrl+Alt+Del từ xa 2026-12-10)

UAC, màn hình khóa và màn hình Ctrl+Alt+Del chạy trên desktop `Winlogon`. Chỉ SYSTEM mở được desktop này. Agent chạy quyền HS nên không chụp được và không gửi input vào được.

**Xem và điều khiển.** Bộ phát quyền SYSTEM (`QLPM.Helper.exe --input-proxy`, đã có từ §10) chạy trong phiên HS khi GV bật "Quyền SYSTEM". Bộ phát thêm pipe `QLPM.ScreenProxy.s<phiên>`. Agent gửi `{ maxWidth, region }`. Bộ phát chuyển luồng sang desktop đang nhận input (`OpenInputDesktop` + `SetThreadDesktop`), chụp bằng GDI, rồi trả `{ ok, width, height, desktop }` kèm một khung điểm ảnh BGRA.

Pipe này có các ràng buộc sau:
- Chủ sở hữu là SYSTEM. Agent kiểm tra điều này trước khi dùng.
- Chỉ nhận đúng `QLPM.Agent.exe` cài trong Program Files, chạy cùng phiên.
- Tồn tại khi GV bật "Quyền SYSTEM" (có hạn thuê, ghi nhật ký GV, HS thấy trong nhật ký giám sát) và mất khi GV tắt.

Agent chụp như sau:
- Desktop đang nhận input là `Default`: chụp như cũ.
- Desktop khác, hoặc Agent không mở được nó: dùng bộ phát nếu có. Nếu không có bộ phát, gửi một khung xám có dòng chữ hướng dẫn GV bật Quyền SYSTEM, thay cho hình đứng yên hoặc màn đen.

**Ctrl+Alt+Del từ xa (`helper.sas`): đã bỏ (2026-12-10)** vì không cần thiết. Bộ cài mới gỡ `SoftwareSASGeneration` nếu chính bản cũ đã đặt (dấu `HKLM\SOFTWARE\QLPM\SasPolicySet`). Máy HS còn bản cũ vẫn hiểu lệnh này, nhưng Console không gửi nữa.

**Trong giờ thi nghiêm ngặt.** `ExamLockdown.lockSecureOptions` (mặc định bật).
- Agent chuyển chính lệnh `quiz.start` đã ký cho Helper. Helper tự kiểm chữ ký, rồi đặt các giá trị DWORD sau = 1:
  - `DisableLockWorkstation`, `DisableTaskMgr`, `DisableChangePassword` trong `HKU\<SID HS>\…\Policies\System`;
  - `NoLogoff` trong `HKU\<SID HS>\…\Policies\Explorer`;
  - `HideFastUserSwitching` trong `HKLM\…\Policies\System`.
- Màn hình Ctrl+Alt+Del khi đó chỉ còn Hủy (và nút nguồn). Win+L không khóa máy được.
- Giá trị cũ được ghi vào `state\exam-policy.json` trước khi đổi. `quiz.stop` (cũng được chuyển cho Helper) trả lại đúng giá trị cũ. Hạn thuê là thời gian làm bài + 10 phút, lùi theo `quiz.extend` và thời gian `quiz.pause` (Agent chuyển hai lệnh này cho Helper; Helper bản cũ trả `unknown-command`, vô hại), không quá mức trần của Helper; hết hạn, hoặc Helper khởi động lại sau khi đã hết hạn, cũng trả lại.
- Không bật được thì GV nhận `lockdown-failed`.
- ExamGuard báo `secure-desktop` (vi phạm) mỗi lần máy chuyển sang desktop bảo mật.

**Hạn chế:**
- Màn hình Ctrl+Alt+Del vẫn hiện, vì Windows không cho chặn nó. Trong giờ thi chỉ bỏ được các lựa chọn trên đó.
- Nút nguồn trên màn hình Ctrl+Alt+Del vẫn tắt được máy. GV sẽ thấy `disconnected`.
- Ở màn hình đăng nhập khi chưa ai đăng nhập, không có phiên HS nên bộ phát không chạy. GV chỉ thấy máy offline.
- Chụp desktop bảo mật dùng GDI nên chậm hơn chụp thường. H.264 vẫn nén từ khung này.
- Chưa thử trên máy thật hay máy ảo. Test tự động chỉ phủ phần logic (registry giả, nền tảng giả). Bộ phát SYSTEM, `SendSAS` và registry thật cần thử trên một máy HS.

## 17. Bật máy qua VLAN, nhiệt độ, gợi ý bảo trì (2026-12-08)

### Bật máy qua VLAN (wake-proxy)

Gói đánh thức (WOL) là broadcast tầng 2, nên không qua router. Trước đây Console chỉ bật được máy cùng mạng với máy GV.

**`agent.wake`** `{ macs: [..] }`, tối đa 64 MAC mỗi lệnh. Một máy HS đang bật phát gói đánh thức trong mạng của nó: broadcast toàn mạng và broadcast có hướng của từng card, 2 lượt cách nhau 1 giây. Lệnh có ký như mọi lệnh khác và không cần quyền quản trị. Lỗi: `no-macs`, `too-many-macs`, `bad-mac`.

**Console chia việc** (`WakePlanner`) cho từng máy cần bật, theo địa chỉ lần cuối thấy máy đó:
- Cùng mạng với máy GV (theo mặt nạ thật của card mạng GV), hoặc chưa từng thấy địa chỉ: Console tự phát như cũ.
- Mạng khác, và có máy HS đang bật ở mạng đó: Console gửi `agent.wake` cho máy đó. Nếu mạng có nhiều máy đang bật thì việc được chia đều giữa chúng.
- Mạng khác, không có máy nào đang bật: Console thử broadcast có hướng (vd. `10.0.3.255`).

Console không biết mặt nạ mạng của VLAN khác, nên coi `/24` là cùng mạng. Đổi bằng `WakeSubnetPrefix` trong `teacher.json`. Vẫn bật theo đợt 5 máy, cách nhau 3 giây. Nhật ký GV `wol.sent` ghi máy nào được nhờ phát hộ.

**Hạn chế:**
- Cần ít nhất một máy đang bật trong VLAN đó. Bật máy đầu tiên của một VLAN đang tắt hết chỉ dựa được vào broadcast có hướng. Đa số router và switch tầng 3 chặn broadcast có hướng theo mặc định (Cisco: `no ip directed-broadcast`). Cách chắc chắn là để một máy luôn bật trong mỗi VLAN, hoặc nhờ quản trị mạng bật `ip directed-broadcast` (hay `ip helper-address` cho UDP 9) trên cổng VLAN đó.
- Địa chỉ lần cuối thấy là địa chỉ của kết nối. Nếu có NAT giữa máy HS và máy GV, địa chỉ này là của NAT và kế hoạch sẽ sai.
- WOL vẫn cần BIOS và card mạng bật Wake on LAN, và máy tắt kiểu Shut down (S5) phải có nguồn chờ. Code không sửa được những điều này.

### Nhiệt độ

`agent.inventory` thêm `temperatures: [{ zone, celsius }]`. Giá trị đọc từ bộ đếm hiệu năng `\Thermal Zone Information(*)\High Precision Temperature` (máy cũ thì dùng `Temperature`) qua PDH. Không cần WMI, quyền quản trị hay driver. Giá trị ngoài khoảng 1–130 °C bị bỏ. Cảnh báo "Nóng" từ 80 °C. Trang Thiết bị có thêm cột Nhiệt độ; Excel có thêm cột "Nhiệt độ (°C)". Báo cáo cũ không có trường này vẫn đọc được.

**Hạn chế:** đây là vùng nhiệt ACPI do BIOS khai báo, thường là bo mạch hoặc vùng quanh CPU, không phải nhiệt độ từng nhân CPU. Nhiều máy bàn không có vùng nào, và nhiều máy để giá trị cố định (vd. 27,9 °C mãi). Đọc nhiệt độ nhân thật cần driver đọc MSR (kiểu WinRing0). Windows đã đưa loại driver này vào danh sách chặn, nên QLPM không cài. Nhiệt độ ổ cứng (SMART) cũng chưa đọc.

### Gợi ý bảo trì

`RoomAdvisor` chạy trên máy GV, đọc kết quả kiểm tra trong 30 ngày gần nhất và Sổ sửa chữa. Gợi ý xếp theo mức Khẩn / Nên làm / Tham khảo, mỗi mục kèm danh sách máy:
- Ổ hệ thống sắp đầy; mức Khẩn khi dưới 2 GB trống.
- Máy nóng; cả phòng nóng (hơn nửa số máy đo được trên 60 °C).
- Mạng: tách lỗi chung một cổng mạng (hơn nửa số máy, ít nhất 3 máy, cùng ping chậm hoặc không ping được: lỗi ở switch hoặc router) khỏi lỗi riêng từng máy (dây, cổng switch).
- Card mạng chỉ chạy 10 Mbps.
- DNS lỗi ở mọi máy; không máy nào ra được Internet.
- RAM dưới 4 GB; lâu chưa khởi động lại; Windows cũ hơn số đông trong phòng.
- Máy sửa từ 3 lần trong 90 ngày; lỗi báo hơn 14 ngày chưa xử lý.
- Kết quả kiểm tra đã cũ.

Đây là luật cố định, không phải mô hình học máy. Nó không đoán được lỗi mà số liệu không cho thấy (ổ cứng sắp hỏng, RAM lỗi…).

**Viết thành kế hoạch bằng AI.** Nút này gửi các gợi ý tới Trợ lý AI đang bật trong Cài đặt (xem §18) để viết lại thành kế hoạch dễ đọc. Mô hình có thể diễn đạt sai, nên Console luôn hiện kèm danh sách gợi ý gốc.

## 18. Trợ lý AI: Ollama hoặc Amazon Bedrock (2026-12-09)

**Cài đặt.** Cài đặt → "Trợ lý AI" chọn một trong ba: Tắt, Ollama trên máy này, hoặc Amazon Bedrock. Lựa chọn lưu trong `teacher.json` ở khóa `ai` (`provider`, `ollamaUrl`, `ollamaModel`, `bedrockRegion`, `bedrockModel`), nhưng người dùng chỉ sửa qua giao diện. Các khóa cũ `AdviceModelUrl`/`AdviceModel` bị bỏ.

- **Ollama.** Chỉ nhận địa chỉ loopback (mặc định `http://127.0.0.1:11434`), nên nội dung không rời máy. Danh sách mô hình lấy từ `/api/tags`; trò chuyện qua `/api/chat` (`stream:false`). Console đặt `num_ctx` theo độ dài tài liệu (8k–64k) vì mặc định của Ollama nhỏ và cắt im lặng phần đầu.
- **Bedrock.** Dùng API key Bedrock (`Authorization: Bearer`). Key **không** nằm trong `teacher.json`: nó được mã hóa DPAPI theo tài khoản Windows ở `bedrock-key.bin` trong thư mục dữ liệu người dùng; ô nhập để trống nghĩa là giữ key cũ, nút "Xóa key" xóa tệp. "Tải danh sách mô hình" gọi `GET bedrock.<vùng>/inference-profiles` (profile hệ thống, mục ghi "profile") và `GET /foundation-models` (ON_DEMAND, ra chữ). Gọi mô hình qua Converse API `bedrock-runtime.<vùng>/model/{id}/converse`. PDF, Word, Excel, HTML, CSV, txt, md được gửi nguyên tệp (tối đa 5 tệp, mỗi tệp 4,5 MB, tên trung tính `TaiLieuN` để tên tệp không thành lời nhắc chèn); định dạng khác hoặc tệp quá lớn được rút chữ tại máy. Ảnh: tối đa 20, mỗi ảnh 3,75 MB.
- **Dữ liệu rời máy.** Với Bedrock, nội dung trò chuyện và tài liệu được gửi lên AWS. Giao diện nhắc điều này ở Cài đặt, cửa sổ trò chuyện và cửa sổ tạo bài giảng. Không nhập thông tin cá nhân của học sinh.

**Rút chữ tài liệu (`DocumentText`).** docx, pptx (theo thứ tự trang chiếu), xlsx (sharedStrings), pdf (PdfPig), html, và các tệp văn bản. Tối đa 200 nghìn ký tự. PDF chỉ chứa ảnh quét không có chữ: báo lỗi, chưa có OCR. Định dạng khác (vd. .doc cũ với Ollama) báo "chưa đọc được".

**Trò chuyện với AI.** Mục "Trò chuyện với AI" ở thanh bên mở một trang trong cửa sổ chính. Phiên chỉ nằm trong bộ nhớ: chuyển sang trang khác vẫn giữ, tắt Console hoặc bấm "Cuộc trò chuyện mới" là mất. Mỗi lượt gửi bằng AI đang cài đặt, nên đổi mô hình giữa chừng vẫn giữ được cuộc trò chuyện. Mỗi lượt đính kèm tối đa 5 tệp. Để không vượt giới hạn mô hình, chỉ lượt gần nhất có tệp mới mang theo tệp; lượt cũ hơn chỉ còn ghi chú tên tệp, và khi lịch sử quá 120 nghìn ký tự thì bỏ dần cặp hỏi–đáp cũ nhất. Lượt bị lỗi không được giữ: câu hỏi và tệp trả lại ô nhập để gửi lại.

**Tạo bài giảng bằng AI.** Trang "Bài giảng / Game" → "Tạo bằng AI…": chọn tối đa 5 tài liệu (tổng 25 MB), nhập tên bài, lớp, yêu cầu thêm, có hay không câu hỏi ôn tập. AI trả về một tệp HTML tự chứa (không dùng CDN, chạy offline trong WebView2 của máy HS), dạng trang chiếu có nút Trước/Sau; câu hỏi ôn tập gửi kết quả qua `window.qlpm.report({diem, tong})` (§ bài giảng). Console tách HTML khỏi phần chữ thừa, vá thẻ đóng nếu câu trả lời bị cắt, cảnh báo nếu bài dùng tài nguyên ngoài, thêm `meta charset` nếu thiếu, rồi lưu vào `Bài giảng AI` trong thư mục tệp lớp. "Dùng bài này" nạp bài vào trang để mở trên máy HS như bài giảng thường. GV nên "Xem thử" trước khi phát vì AI có thể viết sai nội dung.
