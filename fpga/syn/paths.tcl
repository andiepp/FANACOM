# Lists the worst setup paths of the routed engine, one per endpoint, as "slack levels start end".
open_checkpoint [file normalize "[file dirname [info script]]/build/engine_routed.dcp"]
set f [open [file normalize "[file dirname [info script]]/build/paths.txt"] w]
foreach p [get_timing_paths -max_paths 3000 -nworst 1 -setup -slack_lesser_than 0] {
    puts $f "[get_property SLACK $p] [get_property LOGIC_LEVELS $p] [get_property STARTPOINT_PIN $p] [get_property ENDPOINT_PIN $p]"
}
close $f
