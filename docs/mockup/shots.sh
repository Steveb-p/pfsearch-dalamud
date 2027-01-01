#!/bin/bash
# Renders every screenshot of the mockup into this folder, four at a time; or only those named, as in: shots.sh settings none
cd "$(dirname "$0")" || exit 1

if [ ! -f data.js ] || [ ! -d icons ]; then
  echo "data.js or icons/ is missing, so the shots would be blank or lack icons. Extract them from the game first: see README.md." >&2
  exit 1
fi

shot() {
  local profile
  profile=$(mktemp -d)
  google-chrome --headless=new --hide-scrollbars --virtual-time-budget=5000 --user-data-dir="$profile" --window-size="$2" \
    --screenshot="$PWD/$1.png" "file://$PWD/mockup.html?shot=$1" 2>/dev/null
  rm -rf "$profile"
}
export -f shot

while read -r name size; do
  if [ $# -eq 0 ] || [[ " $* " == *" $name "* ]]; then echo "$name $size"; fi
done <<'SHOTS' | xargs -P 4 -L 1 bash -c 'shot "$0" "$1"'
recruitment 760,720
registration-note 760,720
recruitments 1340,720
compact-planned 1340,640
planned 760,720
planned-waiting 760,720
planned-blocked 760,720
planned-asking 760,720
planned-asking-answer 760,720
history 1340,720
history-empty 600,160
history-loading 600,160
history-failed 600,180
recruitments-search 600,340
recruitments-none-found 600,220
quick-hold 760,720
hold 760,960
hold-group 760,960
hold-empty 760,840
change-held 760,860
attention 760,920
auto-update 760,720
someone-left 760,840
either-way 760,820
sync-confirm 760,900
waiting 760,760
answered 760,860
live 760,720
stale 760,720
failed 760,740
compact-failed 1340,640
audience 760,720
audience-search 760,720
audience-unsupported 760,720
outdated 760,760
other-character 760,820
compact-other-character 1340,640
none 760,460
none-no-listing 760,460
reopen 760,460
settings 540,1300
settings-refresh-off 540,440
settings-connect 540,440
settings-waiting 540,440
settings-token 540,440
settings-revoked 540,440
not-connected 760,240
debug 900,540
compact 1340,640
compact-hold 1340,760
compact-stop-holding 1340,640
compact-apply 1340,720
swap 760,720
compact-swap 1340,640
job 760,800
compact-job 1340,640
pf-list 872,636
pf-list-compact 872,636
friend-list 520,440
friend-list-remove 520,440
friend-list-note 520,440
friend-list-edit 560,440
friend-list-problem 520,440
open-ask 760,710
open-audience 760,868
open-later 760,900
plan-form 760,890
plan-duty 760,890
plan-duty-search 760,890
plan-duty-none 760,890
plan-dungeon 760,890
recruitments-plan 760,480
open-not-before 760,710
open-replace 760,710
open-job 760,910
open-hold 1060,868
open-pick 1060,868
open-party 1060,930
open-found 1060,520
criteria-party 1060,700
parties-members 820,780
parties-sharing 1000,800
parties-delete 820,380
friends 900,760
friends-note 900,720
friends-write-note 740,720
friends-note-failed 740,720
friends-pick-groups 740,720
friends-no-groups 740,340
friends-group 740,440
group-new 740,600
group-edit 740,540
group-add-friends 740,440
group-empty 740,440
group-delete 740,500
friends-importing 740,840
friends-done 740,820
friends-empty 740,460
blacklist 740,460
blacklist-remove 1000,460
blacklist-empty 740,340
SHOTS
