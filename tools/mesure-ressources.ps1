# Mesure CPU, GPU et mémoire d'un processus (moyennes sur N secondes).
# Usage : .\mesure-ressources.ps1 -ProcId <pid> [-Seconds 30]
param([int]$ProcId,[int]$Seconds=15)
$p=Get-Process -Id $ProcId; $cores=[Environment]::ProcessorCount; $prev=$p.TotalProcessorTime; $t=Get-Date; $s=@()
1..$Seconds | % { Start-Sleep 1; $p.Refresh(); $now=Get-Date
  $cpu=($p.TotalProcessorTime-$prev).TotalMilliseconds/($now-$t).TotalMilliseconds/$cores*100; $prev=$p.TotalProcessorTime; $t=$now
  $g=try{((Get-Counter "\GPU Engine(pid_$($ProcId)_*)\Utilization Percentage" -ErrorAction Stop).CounterSamples | Measure CookedValue -Sum).Sum}catch{$null}
  $s+=[pscustomobject]@{C=$cpu;G=$g;P=$p.PrivateMemorySize64/1MB;W=$p.WorkingSet64/1MB} }
"CPU%={0:N1} GPU%={1:N1} Private={2:N0}Mo WS={3:N0}Mo Threads={4}" -f ($s|Measure C -Average).Average,($s|?{$_.G -ne $null}|Measure G -Average).Average,($s|Measure P -Average).Average,($s|Measure W -Average).Average,$p.Threads.Count