#!/bin/zsh -l
# ctx.sh <prefix>: in the current context, drive Finder/TextEdit from both drivers via: a plain child (probe),
# the bench, dotnet test, and an MCP client. One line of result each in ~/tcc/out/<prefix>-*.
source ~/tcc/lib.sh; p=$1; fpid=$(pgrep -x Finder)
echo '{"steps":[{"label":"snap","op":"snapshot"}]}' > ~/tcc/snap.json
for s in R N; do eval d=\$$s
  /usr/bin/python3 ~/tcc/probe.py $d $p-probe-$s >/dev/null 2>&1
  /usr/bin/python3 ~/tcc/probe.py $d $p-mcp-$s mcp >/dev/null 2>&1; pkill -x Calculator
  ( cd $B && dotnet bench/Bakeoff.Bench/bin/Release/net10.0/Bakeoff.Bench.dll ctrader --driver $d --pid $fpid --scenario ~/tcc/snap.json --reps 2 --out $O/$p-bench-$s.json > $O/$p-bench-$s.log 2>&1; echo "rc=$?" >> $O/$p-bench-$s.log )
  ( cd $B && BAKEOFF_DRIVER=$d BAKEOFF_APP=/System/Applications/Calculator.app dotnet test tests/Bakeoff.Conformance -c Release --no-build --filter "Name~Snapshot_has_the_window" > $O/$p-test-$s.log 2>&1; echo "rc=$?" >> $O/$p-test-$s.log ); pkill -x Calculator
done
