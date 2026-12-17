# hooks/clocks.sh (post_install, sourced by the setup in the port folder, GAMEDIR=.): Blasphemous's clock profile into
# its launcher (../Blasphemous.sh, written by the setup just before): GPU and memory at full clock while the game runs,
# the CPU on demand up to 1416 MHz (BLAS_CPU_MAX), all put back when the game ends or the launcher is stopped.
# Why (RG353V, 2026-12-11): ArkOS's ondemand profiles let the GPU sit at 200 of 800 MHz and the memory at 324 of
# 1056 between frames; and the RK3566 passes its 70 C trip point within minutes, after which the kernel cuts the GPU
# first, so the CPU's heat is kept down for the GPU. 2-minute walks on a hot handheld (80-84 C): CPU held at 1800 MHz
# 54.9 fps, ondemand to 1800 58.5, to 1608 59.5, to 1416 59.9 (GPU at 800 MHz throughout); memory on ondemand 47.9.
L=../Blasphemous.sh
if [ -f "$L" ] && ! grep -q "clocks_restore()" "$L"; then
  cat > ./.clocks.block <<'BLOCK'
# the clock profile (port hook hooks/clocks.sh): GPU and memory at full clock while the game runs, the CPU on demand
# up to ${BLAS_CPU_MAX:-1416000} kHz to keep its heat down for the GPU (the RK3566 throttles the GPU first past 70 C);
# all put back after
CPUFREQ=/sys/devices/system/cpu/cpu*/cpufreq
GPUGOV=/sys/devices/platform/fde60000.gpu/devfreq/fde60000.gpu/governor
DMCGOV=/sys/devices/platform/dmc/devfreq/dmc/governor
GOV=$(cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor 2>/dev/null)
OLDGPU=$(cat $GPUGOV 2>/dev/null); OLDDMC=$(cat $DMCGOV 2>/dev/null)
CLOCKS_SET=1
clocks_restore() {
  [ -n "$CLOCKS_SET" ] || return 0
  [ -n "$GOV" ] && echo "$GOV" | $ESUDO tee $CPUFREQ/scaling_governor > /dev/null 2>&1
  # the CPU's full limit (cpuinfo_max_freq), not the scaling_max_freq read at the start: on this kernel that can be a
  # heat-lowered limit, and putting it back left the CPU capped (1608 MHz seen, 2026-12-11)
  for c in $CPUFREQ; do cat $c/cpuinfo_max_freq | $ESUDO tee $c/scaling_max_freq > /dev/null 2>&1; done
  [ -n "$OLDGPU" ] && echo "$OLDGPU" | $ESUDO tee $GPUGOV > /dev/null 2>&1
  [ -n "$OLDDMC" ] && echo "$OLDDMC" | $ESUDO tee $DMCGOV > /dev/null 2>&1
  CLOCKS_SET=
}
trap 'clocks_restore; pmhwdec_restore; pm_message_end' EXIT   # also put back if the launcher is stopped
echo ondemand | $ESUDO tee $CPUFREQ/scaling_governor > /dev/null 2>&1
echo ${BLAS_CPU_MAX:-1416000} | $ESUDO tee $CPUFREQ/scaling_max_freq > /dev/null 2>&1
echo performance | $ESUDO tee $GPUGOV $DMCGOV > /dev/null 2>&1
echo "clocks: GPU and memory at full speed, the CPU on demand up to ${BLAS_CPU_MAX:-1416000} kHz, until the game ends"

BLOCK
  awk 'BEGIN { while ((getline l < "./.clocks.block") > 0) b = b l "\n" }
       /^\$GPTOKEYB2 "ua_host"/ && !done { printf "%s", b; done = 1 }
       { print }
       /^echo "game exited \(\$\?\)"$/ { print "clocks_restore" }' "$L" > "$L.clocks" && mv "$L.clocks" "$L" && chmod +x "$L"
  rm -f ./.clocks.block
  if grep -q "clocks_restore()" "$L" && grep -q "^clocks_restore$" "$L"; then echo "clocks: profile added to the launcher"
  else echo "clocks: the launcher's lines were not found: not added"; fi
fi
