cat > ~/inc_all.sh <<'SH'
#!/bin/bash
set -u
R=/home/alexandershm/ternuniverseservice
P=$R/Universe/Universe.pro
S="dotnet /home/alexandershm/IncludeRulesScript/IncludeRulesScript/IncludeRulesScript/bin/Release/net8.0/IncludeRulesScript.dll"
B=/tmp/tu-build/Universe
: > /tmp/inc_changed.txt; : > /tmp/inc_skipped.txt; : > /tmp/inc_all.log
cd "$R" || exit 2
d=$(git status --porcelain); [ -n "$d" ] && { echo "дерево грязное:"; printf '%s\n' "$d" | head; exit 2; }
find Universe -type f \( -name '*.h' -o -name '*.hpp' -o -name '*.hxx' -o -name '*.cpp' -o -name '*.cxx' -o -name '*.cc' \) ! -path '*/generated/*' ! -path '*/build/*' ! -path '*/cmake-build*' ! -name 'moc_*' ! -name 'ui_*' ! -name 'qrc_*' | sort > /tmp/inc_all.txt
echo "всего: $(wc -l < /tmp/inc_all.txt)"
n=0
while read -r f; do
  [ -z "$f" ] && continue; n=$((n+1))
  o=$($S -prj "$P" -fix "$R/$f" -apply 2>&1); rc=$?
  printf '%s\n' "$o" >> /tmp/inc_all.log
  if [ $rc -ne 0 ]; then
    printf '%s\n' "$o" | grep -q 'не найдены' || printf '%s :: %s\n' "$f" "$(printf '%s' "$o" | grep -m1 'ПРОПУЩЕН\|препроцессор\|многострочный\|относительные\|разрешить' || echo иная)" >> /tmp/inc_skipped.txt
  elif ! git --no-pager diff --quiet -- "$f"; then echo "$f" >> /tmp/inc_changed.txt; fi
  [ $((n % 100)) -eq 0 ] && echo "  $n (изм $(wc -l </tmp/inc_changed.txt), проп $(wc -l </tmp/inc_skipped.txt))"
done < /tmp/inc_all.txt
echo "изм: $(wc -l </tmp/inc_changed.txt) проп: $(wc -l </tmp/inc_skipped.txt)"
make -C "$B" -j"$(nproc)" 2>&1 | tee /tmp/inc_build.log | tail -20
grep -i 'error:' /tmp/inc_build.log | grep -viE 'collect2|ld returned|undefined reference' || echo "compile чисто"
grep -iE 'collect2|ld returned|undefined reference' /tmp/inc_build.log | head -3
SH
bash ~/inc_all.sh
