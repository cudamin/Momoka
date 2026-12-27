local checks = {}
local function check(name, passed) checks[#checks + 1] = {name = name, passed = passed, detail = ''} end
local visibility = {}
mp.commandv = function(command, key, value)
    if command == 'script-message' and key == 'momoka-stats-visible' then
        visibility[#visibility + 1] = value
    end
end
update_scale()
local press = fixture_bindings['cycle-stats']
press()
check('playback stats lights the button', visibility[1] == 'yes' and fixture_canvas:find('播放统计') ~= nil)
press()
check('shader stats keeps the highlight', #visibility == 1 and fixture_canvas:find('着色器统计') ~= nil)
check('R11-004 stats reports scroll ownership', fixture_props['user-data/momoka-stats/scrollable'] == true)
check('stats first page truncates tail', not fixture_canvas:find('PASS%-30'))
local scroll = fixture_messages['momoka-scroll']
if scroll then for _ = 1, 30 do scroll('down') end end
check('R11-004 host scroll reaches final pass', fixture_canvas:find('PASS%-30') ~= nil)
press()
check('scroll and redraw do not repeat visibility, third press clears it', table.concat(visibility, ',') == 'yes,no')
check('R11-004 close releases input ownership', fixture_props['user-data/momoka-stats/scrollable'] == false)
local old = fixture_canvas
if scroll then scroll('down') end
check('closed scroll does not redraw', fixture_canvas == old)
fixture_bindings['display-page-2-toggle']()
check('direct page opens scroll ownership', fixture_props['user-data/momoka-stats/scrollable'] == true)
for _, callback in ipairs(fixture_events['start-file'] or {}) do callback() end
check('file boundary closes and releases scroll', fixture_props['user-data/momoka-stats/scrollable'] == false)
check('switching source clears the overlay and highlight', fixture_canvas == '' and table.concat(visibility, ',') == 'yes,no,yes,no')
press()
check('new source opens at playback stats', visibility[5] == 'yes' and fixture_canvas:find('播放统计') ~= nil)
for _, callback in ipairs(fixture_events['start-file']) do callback() end
check('switching source on page one clears the button too', visibility[6] == 'no' and fixture_canvas == '')
fixture_bindings['display-stats']()
display_timer.callback()
check('one-shot timeout resets highlight', visibility[7] == 'yes' and visibility[8] == 'no' and fixture_canvas == '')
fixture_native_command('script-message', 'fixture-result', require('mp.utils').format_json(checks))
