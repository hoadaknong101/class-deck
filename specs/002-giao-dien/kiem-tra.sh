#!/usr/bin/env bash
# Soi các dòng giao diện mới thêm so với main. Luật: specs/002-giao-dien/spec.md
# Dùng: bash specs/002-giao-dien/kiem-tra.sh [nhánh-gốc]
set -u
base="${1:-origin/main}"
cd "$(git rev-parse --show-toplevel)" || exit 2
git rev-parse --verify --quiet "$base^{commit}" >/dev/null || { echo "Không tìm thấy $base"; exit 2; }

# Mỗi dòng mới: file:số dòng:nội dung. Bỏ các file được phép khai báo màu.
added=$(git -c core.quotepath=off diff -U0 "$base"...HEAD -- 'src/*.xaml' 'src/*.cs' \
  ':!src/QLPM.Console/App.xaml' ':!src/QLPM.Console/Common/TableTheme.cs' ':!src/QLPM.Console/Common/AccentTheme.cs' \
  ':!src/QLPM.Agent/Ui/Theme.xaml' ':!src/Shared/FluentMessageBox.cs' |
  awk '/^\+\+\+ /{f=substr($0,7);next} /^@@/{split($3,a,",");n=substr(a[1],2)+0;next} /^\+/{print f":"n":"substr($0,2);n++}')

found=0
check() { # mã luật, lời nhắc, biểu thức, biểu thức bỏ qua
  local hits
  hits=$(printf '%s\n' "$added" | grep -E "$3" | { if [ -n "${4:-}" ]; then grep -vE "$4"; else cat; fi; })
  [ -z "$hits" ] && return
  found=1
  printf '\n[%s] %s\n%s\n' "$1" "$2" "$hits"
}

check FR-010 'Màu ghi cứng. Dòng có SymbolIcon, ToolIconTile được bỏ qua: tự đối chiếu màu với mau-sac.md mục 5' '#[0-9A-Fa-f]{6,8}"|Color\.From(A?rgb|A?Rgb)|[^a-zA-Z]Brushes\.[A-Z]' 'SymbolIcon|ToolIconTile|IconTile|Brushes\.Transparent'
check FR-011 'Bút gán cứng, không đổi theo sáng/tối' 'FindResource\("[A-Za-z]*Brush"\)|StaticResource [A-Za-z]*Brush\}'
check FR-020 'Cỡ chữ ngoài thang' 'FontSize( = |=")[0-9.]+' 'FontSize( = |=")(12|13|14|15|16|18|20|22|24|26|28|30)([^0-9.]|$)'
check FR-040 'Dùng Appearance thay kiểu nút theo vai trò' 'QLPM\.Console/.*Appearance(="| = [A-Za-z.]*ControlAppearance\.)(Primary|Success|Danger|Caution|Info)'
check FR-044 'MessageBox của Windows' '(^|[^t])MessageBox\.Show\('
check FR-045 'Hỏi Có/Không, nên dùng Confirm với tên hành động' 'MessageBoxButton\.YesNo'
check FR-048 'Emoji hoặc ký tự hình trên giao diện' '(Content|Text|Header)( = |=")"?[^"]*(📂|📥|📤|📁|📝|📎|📽|🔒|🔗|🛡|🏠|🖱|👁|🌐|⏹|▶|✕|✖|✋|⭐|➕|❌|✅|🗑)'
check FR-053 'Ba dấu chấm thay vì ký tự …' '(Content|Header|Text)( = |=")"?[^"]*\.\.\."'

[ "$found" = 0 ] && echo 'Không thấy chỗ nào sai trong các dòng mới.'
exit "$found"
