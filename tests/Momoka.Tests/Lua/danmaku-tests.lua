local checks = {}
local function check(name, callback)
    local ok, error = pcall(callback)
    checks[#checks + 1] = {name = name, passed = ok, detail = ok and '' or tostring(error)}
end
local function require_true(value, message) if not value then error(message or 'assertion failed') end end
local function fire(name) for _, callback in ipairs(fixture_events[name] or {}) do callback({event = name}) end end
local function call(name, ...) fixture_messages[name](...) end
local function change_property(name, value)
    fixture_properties[name] = value
    local observer = fixture_observers[name]
    require_true(type(observer) == 'function', 'property is not observed: ' .. name)
    observer(name, value)
end
local function restart()
    fixture_clock = 0
    fixture_properties = {pause = false, fullscreen = false, ['window-maximized'] = false, ['time-pos'] = 0}
    host_window_big, host_monitor_height, host_window_revision, native_monitor_height = false, nil, 0, nil
    fixture_canvas = {1280, 720}
    fixture_commands = {}
    fire('start-file'); fire('file-loaded')
end
local function load(entries, preferences, id)
    local opts = preferences or {show = true, opacity = 70, fontSize = 36, speed = 1, area = 50, density = 40}
    local value = tostring(id or 1)
    call('momoka-danmaku-begin', tostring(serial), value, utils.format_json(opts))
    call('momoka-danmaku-chunk', tostring(serial), value, utils.format_json(entries))
    call('momoka-danmaku-commit', tostring(serial), value)
end
local function comment(time, text, mode, color) return {time = time, text = text, mode = mode or 1, color = color or 16777215} end

check('handshake includes file serial and commit includes transfer id and count', function()
    restart()
    require_true(fixture_commands[1][2] == 'momoka-danmaku-ready' and fixture_commands[1][3] == tostring(serial))
    load({comment(0, '测试')}, nil, 42)
    local command = fixture_commands[#fixture_commands]
    require_true(command[2] == 'momoka-danmaku-loaded' and command[3] == tostring(serial) .. ':42:1')
end)
check('scrolling follows video clock, not wall clock', function()
    restart(); load({comment(0, '滚动测试')})
    local first = overlay.data:match('pos%(([%d.%-]+),')
    fixture_properties['time-pos'] = 2; render()
    local second = overlay.data:match('pos%(([%d.%-]+),')
    require_true(tonumber(second) < tonumber(first), 'scroll did not advance')
    fixture_properties['time-pos'] = 20; render(); require_true(overlay.data == '', 'expired comment remains')
    fixture_properties['time-pos'] = 2; render(); require_true(overlay.data:find('滚动测试', 1, true), 'backward seek did not restore comment')
end)
check('pause stops periodic work and seek while paused renders current position', function()
    restart(); load({comment(0, '暂停测试')})
    require_true(timer.enabled, 'active playback timer is off')
    fixture_properties.pause = true; sync_timer(); require_true(not timer.enabled, 'paused timer still running')
    fixture_properties['time-pos'] = 3
    fixture_observers['time-pos'](); require_true(overlay.data:find('暂停测试', 1, true))
    fixture_properties.pause = false; sync_timer(); require_true(timer.enabled)
end)
check('hidden comments preserve transfer but do not run timer', function()
    restart(); load({comment(0, '隐藏测试')}, {show = false})
    require_true(not timer.enabled and overlay.removed)
    require_true(#comments == 1, 'visibility destroyed preference/data')
end)
check('stale file or transfer cannot replace current comments', function()
    restart(); local old = serial; load({comment(0, '旧片')})
    restart(); load({comment(0, '新片')}, nil, 2)
    call('momoka-danmaku-begin', tostring(old), '99', utils.format_json({show = true}))
    call('momoka-danmaku-chunk', tostring(old), '99', utils.format_json({comment(0, '迟到旧片')}))
    call('momoka-danmaku-commit', tostring(old), '99')
    call('momoka-danmaku-chunk', tostring(serial), '1', utils.format_json({comment(0, '迟到旧请求')}))
    require_true(#comments == 1 and comments[1].text == '新片')
    call('momoka-danmaku-clear', tostring(old), '100'); require_true(#comments == 1)
    call('momoka-danmaku-begin', tostring(serial), '1', utils.format_json({show = true}))
    require_true(#comments == 1 and comments[1].text == '新片', 'older begin replaced current same-file transfer')
    call('momoka-danmaku-clear', tostring(serial), '1')
    require_true(#comments == 1, 'older clear removed current same-file transfer')
end)
check('end-file clears data and overlay and cancels timer', function()
    restart(); load({comment(0, '收场')}); fire('end-file')
    require_true(#comments == 0 and #layout == 0 and not loaded and not timer.enabled and overlay.removed)
end)
check('all ordinary modes have separate lanes within selected area', function()
    restart(); load({comment(0, '滚动', 1), comment(0, '顶部', 5), comment(0, '底部', 4)})
    require_true(#layout == 3)
    local positions = {}
    for _, item in ipairs(layout) do
        require_true(item.y >= 0 and item.y + options.fontSize <= 360, 'half-screen area overflow')
        require_true(not positions[item.y], 'different modes overlap')
        positions[item.y] = true
    end
end)
check('quarter-screen default font keeps a scrolling lane for mixed comments', function()
    restart(); local entries = {}
    for index = 1, 12 do entries[#entries + 1] = comment(index % 3, '滚动' .. index, 1) end
    entries[#entries + 1] = comment(0, '顶部', 5)
    entries[#entries + 1] = comment(0, '底部', 4)
    load(entries, {show = true, fontSize = 36, area = 25, density = 100})
    local scroll, top, bottom = 0, 0, 0
    for _, entry in ipairs(layout) do
        if entry.mode == 1 then scroll = scroll + 1
        elseif entry.mode == 5 then top = top + 1
        else bottom = bottom + 1 end
    end
    require_true(scroll >= 1, 'scrolling comments were cleared in a quarter-screen region')
    require_true(top + bottom >= 1, 'quarter-screen region lost all fixed lanes')
    for _, entry in ipairs(layout) do require_true(entry.y + 36 <= 180, 'quarter-screen lane overflow') end
    fixture_properties['time-pos'] = 0; render()
    require_true(overlay.data:find('滚动', 1, true), 'scrolling comment never reached ASS output')
end)
check('single-line region preserves scrolling without requiring conflicting fixed modes', function()
    restart(); local entries = {}
    for index = 1, 4 do entries[#entries + 1] = comment(index % 2, '滚动' .. index, 1) end
    entries[#entries + 1] = comment(0, '顶部', 5)
    entries[#entries + 1] = comment(0, '底部', 4)
    load(entries, {show = true, fontSize = 64, area = 25, density = 40})
    local scroll = 0
    for _, entry in ipairs(layout) do
        if entry.mode == 1 then scroll = scroll + 1 end
        require_true(entry.row == 1 and entry.y + 64 <= 180, 'single-line lane escaped the selected region')
    end
    require_true(scroll >= 1, 'single-line region cleared the scrolling lane')
    fixture_properties['time-pos'] = 0; render()
    require_true(overlay.data:find('滚动', 1, true), 'single-line scrolling never reached ASS output')
end)
check('roomy region keeps the fixed lanes at a fifth and scrolling lanes in the middle', function()
    restart(); local entries = {}
    for index = 1, 100 do entries[#entries + 1] = comment(0, '顶部' .. index, 5) end
    for index = 1, 100 do entries[#entries + 1] = comment(index * 0.01, '滚动' .. index, 1) end
    for index = 1, 100 do entries[#entries + 1] = comment(0, '底部' .. index, 4) end
    load(entries, {show = true, fontSize = 36, area = 100, density = 100, scaleWithWindow = false})
    -- 固定 36 像素、满屏高是 11 行：顶/底各 floor(11/5)=2 行，滚动占中间 3..9 行。
    local top, scroll_low, scroll_high, bottom = 0, math.huge, 0, math.huge
    for _, entry in ipairs(layout) do
        if entry.mode == 5 then top = math.max(top, entry.row)
        elseif entry.mode == 4 then bottom = math.min(bottom, entry.row)
        else
            scroll_low = math.min(scroll_low, entry.row)
            scroll_high = math.max(scroll_high, entry.row)
        end
    end
    require_true(top == 2, 'top lanes no longer take floor(rows/5)')
    require_true(scroll_low == 3 and scroll_high == 9, 'scrolling lanes no longer fill the middle rows')
    require_true(bottom == 10, 'bottom lanes no longer start after the scrolling rows')
end)
check('file-loaded without start-file announces serial one and still renders', function()
    -- 模拟脚本晚于 start-file 才装载：序号仍是 0，file-loaded 必须把它补成宿主契约接受的正整数。
    serial, loaded, transfer, highest_transfer = 0, false, nil, 0
    comments, layout = {}, {}
    fixture_commands = {}
    fire('file-loaded')
    require_true(fixture_commands[1] and fixture_commands[1][2] == 'momoka-danmaku-ready'
        and fixture_commands[1][3] == '1', 'missing start-file did not repair the announced serial')
    require_true(loaded, 'file-loaded did not mark the layer loaded')
    load({comment(0, '补发渲染')})
    require_true(#layout == 1, 'repaired serial cannot accept a transfer')
    fixture_properties['time-pos'] = 0; render()
    require_true(overlay.data:find('补发渲染', 1, true), 'repaired serial cannot render')
end)
check('font and region extremes keep every line inside region', function()
    for _, font in ipairs({20, 36, 64}) do
        for _, area in ipairs({25, 50, 75, 100}) do
            restart(); local entries = {}
            for index = 1, 80 do entries[#entries + 1] = comment(0, tostring(index), ({1, 4, 5})[(index % 3) + 1]) end
            load(entries, {show = true, fontSize = font, area = area, density = 100})
            for _, item in ipairs(layout) do require_true(item.y + font <= 720 * area / 100, 'region overflow') end
        end
    end
end)
check('density bounds concurrent visible comments', function()
    restart(); local entries = {}
    for index = 1, 200 do entries[#entries + 1] = comment(0, tostring(index)) end
    load(entries, {show = true, fontSize = 20, area = 100, density = 10})
    require_true(#layout <= 10 and #layout > 0)
end)
check('scroll lanes reject catch-up collision for faster long successor', function()
    restart(); width = 1280
    local first = {start = 0, width = 100, duration = 8}
    require_true(not eligible(first, 1, 600, 8), 'long faster comment catches the previous comment')
    require_true(eligible(first, 4, 600, 8), 'safe lane never reopens')
end)
check('speed and delay alter schedule and remain finite after invalid options', function()
    restart(); load({comment(2, '延迟')}, {show = true, speed = 1, delay = 1.5})
    local normal_duration = layout[1].duration
    restart(); load({comment(2, '延迟')}, {show = true, speed = 2, delay = 1.5})
    require_true(layout[1].start == 3.5 and normal_duration > 0 and math.abs(layout[1].duration * 2 - normal_duration) < 0.000001,
        'speed two did not halve the Bilibili duration')
    load({comment(0, '非法值')}, {show = true, opacity = -1, fontSize = 1000, speed = -2, area = 999, density = 999}, 2)
    require_true(options.opacity == 10 and options.fontSize == 64 and options.speed == 0.5 and options.area == 100 and options.density == 100)
end)
check('UTF8 and ASS metacharacters remain literal and do not execute tags', function()
    restart(); load({comment(0, '{\\pos(0,0)}\\N你好😀', 5, 255)})
    require_true(overlay.data:find('\\{', 1, true), 'brace not escaped')
    require_true(not overlay.data:find('{\\pos(0,0)}', 1, true), 'untrusted position tag entered output')
    require_true(overlay.data:find('你好😀', 1, true), 'UTF8 lost')
    local real = fixture_native_overlay('ass-events')
    real.res_x, real.res_y, real.data, real.hidden, real.compute_bounds = 1280, 720, overlay.data, true, true
    local ok, result = pcall(function() return real:update() end)
    real:remove()
    require_true(ok and result ~= nil, 'real libass rejected output')
end)
check('wide and narrow windows rebuild virtual width without stretching font', function()
    restart(); load({comment(0, '比例测试')})
    fixture_canvas = {760, 900}; render()
    require_true(math.abs(overlay.res_x - 760 / 900 * 720) < 0.01 and overlay.res_y == 720)
    fixture_canvas = {1920, 1080}; render()
    require_true(math.abs(overlay.res_x - 1280) < 0.01)
end)
check('invalid mode, time, color and nontext comments are discarded', function()
    restart(); load({42, comment(-1, 'bad'), comment(0, 'bad', 7), comment(0, 'bad', 1, -1),
        {time = 'x', text = 'bad', mode = 1, color = 1}, {time = 0, text = 42, mode = 1, color = 1}, comment(0, 'good')})
    require_true(#comments == 1 and comments[1].text == 'good')
end)
check('empty libraries stop timer and still send successful zero receipt', function()
    restart(); load({})
    require_true(not timer.enabled and overlay.removed)
    require_true(fixture_commands[#fixture_commands][3] == tostring(serial) .. ':1:0')
end)
local function visible_x()
    return tonumber(overlay.data:match('pos%(([%d.%-]+),'))
end
local function visual_font_pixels()
    return tonumber(overlay.data:match('\\fs([%d.]+)')) * fixture_canvas[2] / overlay.res_y
end
local function real_bounds(data)
    local actual = fixture_native_overlay('ass-events')
    actual.res_x, actual.res_y, actual.data = overlay.res_x, overlay.res_y, data or overlay.data
    actual.hidden, actual.compute_bounds = true, true
    local result = actual:update()
    actual:remove()
    require_true(type(result) == 'table' and type(result.x0) == 'number' and type(result.y1) == 'number', 'native ASS bounds unavailable')
    return result
end
local function full_library()
    local entries = {}
    for index = 1, 100 do entries[#entries + 1] = comment(0, 'row ' .. tostring(index), 5) end
    return entries
end
local function output_bounds()
    local bounds = {}
    for data in overlay.data:gmatch('[^\n]+') do bounds[#bounds + 1] = real_bounds(data) end
    return bounds
end
local function intersects(a, b)
    return math.min(a.x1, b.x1) > math.max(a.x0, b.x0)
        and math.min(a.y1, b.y1) > math.max(a.y0, b.y0)
end
local function distinct_mixed_comments()
    -- Distinct texts survive the host's default deduplication; fixed entries deliberately arrive first.
    return {comment(0, 'TOP', 5), comment(0, 'BOTTOM', 4), comment(0, 'SCROLL', 1)}
end
for _, size in ipairs({{64, 25}, {36, 25}, {36, 100}}) do
check('physical row glyphs stay separate at font/area=' .. size[1] .. '/' .. size[2], function()
    for _, density_mode in ipairs({0, 1}) do
        restart(); load(distinct_mixed_comments(), {show=true,fontSize=size[1],area=size[2],density=40,
            preventOverlap=true,densityMode=density_mode})
        local scroll = false
        for _, entry in ipairs(layout) do scroll = scroll or entry.mode == 1 end
        require_true(scroll, 'same-time fixed modes evicted all scrolling comments')
        for _, position in ipairs({0.5, 2, 4, 5.5}) do
            fixture_properties['time-pos'] = position; render()
            local bounds = output_bounds()
            require_true(#bounds > 0, 'safe planning dropped every visible comment')
            for i = 1, #bounds do for j = i + 1, #bounds do
                require_true(not intersects(bounds[i], bounds[j]),
                    'shared row emitted intersecting libass bounds at font/area/time=' .. size[1] .. '/' .. size[2] .. '/' .. position)
            end end
        end
    end
end)
end
check('shared fixed and scrolling rows admit other modes only after their live owner expires', function()
    restart()
    load({comment(0,'SCROLL',1),comment(0,'TOP',5)},
        {show=true,fontSize=64,area=25,density=40,preventOverlap=true})
    local release_time = layout[1].duration + 1
    restart()
    load({comment(0,'SCROLL',1),comment(0,'TOP',5),comment(4,'BLOCKED',4),comment(release_time,'LATER',4)},
        {show=true,fontSize=64,area=25,density=40,preventOverlap=true})
    require_true(#layout == 2 and layout[1].mode == 1 and layout[2].text == 'LATER',
        'cross-type live occupancy was ignored or never released')
    fixture_properties['time-pos'] = release_time + 1; render()
    require_true(overlay.data:find('LATER',1,true), 'shared row never recovered after scroll expiry')
    restart()
    load({comment(0,'FIRST FIXED',5),comment(1,'BLOCKED SCROLL',1),comment(6,'NEXT SCROLL',1)},
        {show=true,fontSize=64,area=25,density=40,preventOverlap=true})
    require_true(#layout == 2 and layout[1].mode == 5 and layout[2].mode == 1,
        'scrolling ignored an earlier fixed owner or failed to recover after it')
end)
check('shared-row collisions remain allowed only with prevention disabled or overlap density', function()
    for _, preferences in ipairs({{preventOverlap=false,densityMode=0},{preventOverlap=true,densityMode=2}}) do
        for _, font in ipairs({36, 64}) do
            restart(); load(distinct_mixed_comments(), {show=true,fontSize=font,area=25,density=40,
                preventOverlap=preferences.preventOverlap,densityMode=preferences.densityMode})
            fixture_properties['time-pos'] = 4; render()
            local bounds, collision = output_bounds(), false
            require_true(#bounds == 3, 'overlap opt-out still discarded a mode')
            for i = 1, #bounds do for j = i + 1, #bounds do collision = collision or intersects(bounds[i], bounds[j]) end end
            require_true(collision, 'overlap opt-out control did not exercise a real collision')
        end
    end
end)
check('window scaling can be disabled without stretching fixed pixel text', function()
    restart(); load({comment(0, '缩放')}, {show = true, scaleWithWindow = false})
    require_true(math.abs(visual_font_pixels() - 36) < 0.01)
    fixture_canvas = {1920, 1080}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 36) < 0.02, 'fixed pixel font grew with window')
    fixture_canvas = {640, 360}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 36) < 0.02, 'fixed pixel font shrank with window')
    fixture_canvas = {320, 180}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 36) < 0.02, 'fixed pixel font shrank in a tiny window')
end)
check('2K reference font size stays the same in ordinary and fullscreen windows', function()
    restart(); load({comment(0, '2K基准字号')}, {show = true})
    fixture_canvas = {2560, 1440}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, '2K window differs from the calibrated font size')
    fixture_canvas = {1920, 1080}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, '1080p canvas on the 2K screen changed the font')
    fixture_canvas = {640, 360}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'ordinary window was mistaken for a tiny window')
    fixture_canvas = {2560, 1440}
    change_property('fullscreen', true)
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, '2K fullscreen changed the reference font size')
end)
check('paused native window scales with the display it actually moves to', function()
    restart(); fixture_properties.pause = true
    change_property('display-height', 1080)
    load({comment(0, '原生跨屏', 5)}, {show = true, monitorHeight = 0, windowRevision = 0})
    require_true(math.abs(visual_font_pixels() - 24.75) < 0.03, '1080p monitor did not set its own pixel font')
    fixture_canvas = {1920, 1080}
    change_property('fullscreen', true)
    require_true(math.abs(visual_font_pixels() - 24.75) < 0.03, '1080p fullscreen changed the font')
    fixture_canvas = {1280, 720}
    change_property('fullscreen', false)
    change_property('display-height', 2160)
    require_true(math.abs(visual_font_pixels() - 49.5) < 0.03, '4K monitor did not update the paused window')
    change_property('display-height', nil)
    require_true(math.abs(visual_font_pixels() - 49.5) < 0.03, 'unavailable monitor height discarded the last reading')
    change_property('display-height', 1440)
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'returning to 2K did not restore the reference font')
end)
check('only tiny windowed canvases shrink, while fullscreen keeps the reference size', function()
    restart(); load({comment(0, '全屏字号')}, {show = true})
    fixture_canvas = {1280, 600}
    change_property('fullscreen', true)
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'fullscreen changed the selected physical font size')
    fixture_canvas = {640, 180}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'low-resolution fullscreen was mistaken for a small window')
    change_property('fullscreen', false)
    require_true(math.abs(visual_font_pixels() - 33 * 16 / 27) < 0.03, 'tiny window did not shrink to its minimum')
    fixture_canvas = {640, 313}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33 * 313 / 314) < 0.03, 'tiny-window scaling was discontinuous at its upper boundary')
    fixture_canvas = {640, 314}; fire('seek')
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'normal-size window did not recover the selected font size')
end)
check('invalid monitor heights are ignored and disabled window scaling remains fixed', function()
    restart(); load({comment(0, '固定字号')}, {show = true, scaleWithWindow = false, fontSize = 36})
    fixture_canvas = {2560, 1440}; fire('seek')
    change_property('display-height', 0)
    require_true(math.abs(visual_font_pixels() - 36) < 0.03, 'invalid monitor height changed the font')
    change_property('display-height', 2160)
    require_true(math.abs(visual_font_pixels() - 36) < 0.03, 'disabled scaling changed the fixed pixel font')
end)
check('integrated fullscreen state disables small-window scaling and restores it on exit', function()
    restart(); fixture_canvas = {640, 180}
    load({comment(0, '集成全屏字号')}, {show = true, windowFormBig = true, monitorHeight = 1440, windowRevision = 1})
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'initial fullscreen state was missing from the danmaku transfer')
    call('momoka-danmaku-window-form', 'no', '1440', '2')
    require_true(math.abs(visual_font_pixels() - 33 * 16 / 27) < 0.03, 'integrated tiny-window state did not shrink')
    call('momoka-danmaku-window-form', 'yes', '1080', '3')
    require_true(math.abs(visual_font_pixels() - 24.75) < 0.03, 'integrated fullscreen on a 1080p monitor used the wrong font')
    call('momoka-danmaku-window-form', 'no', '1440', '4')
    require_true(math.abs(visual_font_pixels() - 33 * 16 / 27) < 0.03, 'integrated tiny-window state failed to restore scaling a second time')
end)
check('older host messages cannot roll back the current fullscreen or display size', function()
    restart(); fixture_canvas = {640, 180}
    load({comment(0, '集成起播')}, {show = true, windowFormBig = false, monitorHeight = 1440, windowRevision = 1})
    call('momoka-danmaku-window-form', 'yes', '2160', '4')
    change_property('display-height', 1080)
    call('momoka-danmaku-window-form', 'no', '1080', '3')
    call('momoka-danmaku-window-form', 'no', '1', '5')
    load({comment(0, '迟到配置')}, {show = true, windowFormBig = false, monitorHeight = 1080, windowRevision = 2}, 2)
    require_true(math.abs(visual_font_pixels() - 49.5) < 0.03, 'stale window state replaced the latest host resolution and fullscreen')
    call('momoka-danmaku-window-form', 'yes', '1080', '5')
    require_true(math.abs(visual_font_pixels() - 24.75) < 0.03, 'invalid height should not consume the next revision')
    fire('start-file'); fire('file-loaded')
    load({comment(0, '同窗换片')}, {show = true, windowFormBig = true, monitorHeight = 2160, windowRevision = 4})
    require_true(math.abs(visual_font_pixels() - 24.75) < 0.03, 'same-window load reset the latest display ownership')
end)
check('maximized mpv window keeps the selected font size at low canvas height', function()
    restart(); load({comment(0, '最大化字号')}, {show = true})
    fixture_canvas = {640, 180}
    change_property('window-maximized', true)
    require_true(math.abs(visual_font_pixels() - 33) < 0.03, 'maximized mpv window was mistaken for a small window')
    change_property('window-maximized', false)
    require_true(math.abs(visual_font_pixels() - 33 * 16 / 27) < 0.03, 'restoring a tiny mpv window did not restore scaling')
end)
check('default scroll duration follows Bilibili viewport speed curve', function()
    -- Use fixed ASS widths so this test isolates the official viewport formula and
    -- the production ASS-to-physical width conversion from the heuristic measurer.
    local saved_text_width = text_width
    text_width = function() return fixture_canvas[2] == 720 and 155 or 107 end
    restart(); fixture_canvas = {1280, 720}; load({comment(0, 'ABCD')}, {show = true})
    local ordinary = layout[1].duration
    restart(); fixture_canvas = {1920, 1080}; load({comment(0, 'ABCD')}, {show = true})
    local enlarged = layout[1].duration
    text_width = saved_text_width
    require_true(math.abs(ordinary - 10.09846509625114) < 0.000001, 'ordinary viewport differs from the web duration vector')
    require_true(math.abs(enlarged - 13.097743752969919) < 0.000001, 'enlarged viewport differs from the physical-width web vector')
end)
check('subtitle avoidance reserves bottom fifth and restores it on main track visibility changes', function()
    restart()
    fixture_properties.sid, fixture_properties['sub-visibility'] = 2, true
    load(full_library(), {show = true, area = 100, density = 100, avoidSubtitles = true})
    local reserved_count = #layout
    for _, entry in ipairs(layout) do require_true(entry.y + 36 <= 576, 'selected visible subtitles have no safe region') end
    fixture_properties['sub-visibility'] = false
    require_true(type(fixture_observers['sub-visibility']) == 'function', 'subtitle visibility is not observed')
    fixture_observers['sub-visibility']()
    require_true(#layout > reserved_count, 'hiding subtitles did not restore full region')
    fixture_properties['sub-visibility'] = true; fixture_observers['sub-visibility']()
    require_true(#layout == reserved_count, 'showing subtitles did not restore protection')
    fixture_properties.sid = 'no'; fixture_observers.sid()
    require_true(#layout > reserved_count, 'unselected subtitles still reserve space')
end)
check('subtitle avoidance accepts secondary and bitmap tracks without depending on subtitle text', function()
    restart()
    fixture_properties.sid, fixture_properties['sub-visibility'] = -2, true
    fixture_properties['secondary-sid'], fixture_properties['secondary-sub-visibility'] = 7, true
    fixture_properties['sub-text'], fixture_properties['secondary-sub-text'] = '', ''
    load(full_library(), {show = true, area = 100, density = 100, avoidSubtitles = true})
    local protected = #layout
    for _, entry in ipairs(layout) do require_true(entry.y + 36 <= 576, 'secondary bitmap subtitle region was ignored') end
    fixture_properties['secondary-sub-visibility'] = false
    require_true(type(fixture_observers['secondary-sub-visibility']) == 'function')
    fixture_observers['secondary-sub-visibility']()
    require_true(#layout > protected)
    fixture_properties['secondary-sid'] = 'auto'; fixture_properties['secondary-sub-visibility'] = true
    fixture_observers['secondary-sid']()
    require_true(#layout > protected, 'auto without an actual selected track reserves space')
end)
check('subtitle avoidance leaves an already restricted half-screen region unchanged', function()
    restart(); load(full_library(), {show = true, area = 50, density = 100, avoidSubtitles = true})
    local count = #layout
    fixture_properties.sid, fixture_properties['sub-visibility'] = 3, true
    if fixture_observers.sid then fixture_observers.sid() end
    require_true(#layout == count, 'safe half-screen region was unnecessarily reduced')
end)
check('more density uses extra nonoverlapping rows while the legacy hard cap remains effective', function()
    restart(); load(full_library(), {show = true, area = 100, density = 100, densityMode = 0})
    local normal = #layout
    load(full_library(), {show = true, area = 100, density = 100, densityMode = 1}, 2)
    require_true(#layout > normal, 'more mode adds no rows')
    local positions = {}
    for _, entry in ipairs(layout) do require_true(not positions[entry.y], 'more mode overlaps fixed rows'); positions[entry.y] = true end
    load(full_library(), {show = true, area = 100, density = 10, densityMode = 1}, 3)
    require_true(#layout <= 10, 'more mode bypassed the hard cap')
end)
check('overlap density reuses full lanes but never exceeds the requested concurrent cap', function()
    restart(); load(full_library(), {show = true, area = 25, density = 40, densityMode = 2})
    require_true(#layout == 40, 'overlap mode still discards full lanes')
    local positions, overlapping = {}, false
    for _, entry in ipairs(layout) do overlapping = overlapping or positions[entry.y] == true; positions[entry.y] = true end
    require_true(overlapping, 'overlap mode did not reuse lanes')
    require_true(#layout <= options.density)
end)
check('disabling overlap prevention admits full lanes and re-enabling restores safe planning', function()
    restart(); load(full_library(), {show = true, area = 25, density = 40, preventOverlap = true})
    local safe = #layout
    load(full_library(), {show = true, area = 25, density = 40, preventOverlap = false}, 2)
    require_true(#layout == 40 and #layout > safe, 'overlap switch has no rendering effect')
    load(full_library(), {show = true, area = 25, density = 40, preventOverlap = true}, 3)
    require_true(#layout == safe, 'safe planning was not restored')
end)
check('font family and bold styles reach actual ASS without accepting font tag injection', function()
    restart(); load({comment(0, 'Font中文😀', 5)}, {show = true, fontFamily = 'Arial', bold = true})
    require_true(overlay.data:find('\\fnArial', 1, true) and overlay.data:find('\\b1', 1, true), 'requested font/bold was ignored')
    local first = real_bounds()
    require_true(first.x1 > first.x0 and first.y1 > first.y0)
    load({comment(0, 'plain', 5)}, {show = true, opacity = 70, fontFamily = 'Microsoft YaHei', bold = false}, 2)
    require_true(overlay.data:find('\\fnMicrosoft YaHei\\fs', 1, true) and overlay.data:find('\\b0', 1, true),
        'explicit legacy regular font was replaced')
    require_true(overlay.data:find('\\alpha&H4D&', 1, true), 'explicit legacy 70% opacity was replaced')
    load({comment(0, 'safe', 5)}, {show = true, fontFamily = 'Arial}\\pos(0,0){', bold = true}, 3)
    require_true(not overlay.data:find('Arial}\\pos', 1, true), 'font name injected ASS position')
    real_bounds()
end)
check('missing appearance uses 80% opacity, Microsoft YaHei Semibold and heavy ink', function()
    restart(); load({comment(0, 'Style测试', 5)}, {show = true, borderStyle = 0})
    local normal = real_bounds()
    require_true(overlay.data:find('\\bord0.350\\blur0.550\\shad0.000', 1, true), 'outline is not a centered soft edge')
    load({comment(0, 'Style测试', 5)}, {show = true}, 2)
    local heavy = real_bounds()
    require_true(overlay.data:find('\\fnMicrosoft YaHei Semibold\\fs', 1, true), 'default font is not Semibold')
    require_true(overlay.data:find('\\alpha&H33&', 1, true), 'default opacity is not 80%')
    require_true(options.borderStyle == 1 and overlay.data:find('\\bord0.900\\blur0.550\\shad0.000', 1, true),
        'default heavy ink is not a stronger centered soft edge')
    require_true(normal.x1 > normal.x0 and heavy.x1 > heavy.x0, 'a soft style lost its native glyphs')
end)
check('solid black glyphs use a white edge and colored glyphs retain a black edge in every style and lane', function()
    local entries = {comment(0, 'Black', 5, 0), comment(0, 'Color', 4, 0x1280DC), comment(0, 'White', 1)}
    for _, style in ipairs({0, 1, 2}) do
        restart(); fixture_properties['time-pos'] = 1.5
        load(entries, {show = true, area = 100, borderStyle = style})
        local black = overlay.data:match('[^\n]+Black')
        local color = overlay.data:match('[^\n]+Color')
        local white = overlay.data:match('[^\n]+White')
        local function has_colors(line, fill, edge)
            return line and line:find('\\1c&H' .. fill .. '&', 1, true)
                and line:find('\\3c&H' .. edge .. '&\\4c&H' .. edge .. '&', 1, true)
        end
        require_true(has_colors(black, '000000', 'FFFFFF'), 'black glyph has no white edge')
        require_true(has_colors(color, 'DC8012', '000000'), 'color glyph has an incorrect edge or fill')
        require_true(has_colors(white, 'FFFFFF', '000000'), 'white glyph has an incorrect edge or fill')
        real_bounds()
    end
end)
check('projection keeps a soft edge and one physical pixel of offset on different canvas heights', function()
    for _, canvas in ipairs({{640, 360}, {2560, 1440}}) do
        restart(); fixture_canvas = canvas
        load({comment(0, 'Style测试', 5)}, {show = true, opacity = 70, borderStyle = 2})
        local function pixels(tag)
            local value = tonumber(overlay.data:match('\\' .. tag .. '([%d.]+)'))
            require_true(value ~= nil, 'missing projection parameter ' .. tag)
            return value * canvas[2] / overlay.res_y
        end
        require_true(math.abs(pixels('shad') - 1) < 0.01, 'diagonal offset changed with canvas scale')
        require_true(math.abs(pixels('blur') - 0.65) < 0.01 and math.abs(pixels('bord') - 0.15) < 0.01,
            'soft edge changed with canvas scale')
        require_true(overlay.data:find('\\alpha&H4D&\\4a&HA6&', 1, true), 'shadow alpha did not follow text opacity')
        real_bounds()
    end
end)
check('font and bold changes refresh width caches used to prevent collisions', function()
    restart(); load({comment(0, 'WW中文😀')}, {show = true, borderStyle = 0})
    local plain = layout[1].width
    options.bold = true; rebuild()
    require_true(layout[1].width > plain, 'bold reused unstyled width')
    local old_key = comments[1].measured_key
    options.fontFamily = 'Arial'; rebuild()
    require_true(comments[1].measured_key ~= old_key, 'family change retained width cache key')
end)
check('changing edge style on the same video preserves scrolling width, speed and lane spacing', function()
    restart(); fixture_properties['time-pos'] = 2
    local entries = {comment(0, '在路上'), comment(0, '第二行')}
    load(entries, {show = true, borderStyle = 0})
    require_true(#layout == 2, 'missing scrolling lanes')
    local width, duration, y, x = layout[1].width, layout[1].duration, layout[2].y, visible_x()
    for _, style in ipairs({1, 2}) do
        load(entries, {show = true, borderStyle = style}, style + 1)
        require_true(#layout == 2 and layout[1].width == width and layout[1].duration == duration
            and layout[2].y == y and visible_x() == x, 'edge style changed the geometry of moving comments')
    end
end)
check('real glyph bounds stay inside every chosen region for bold and border style extremes', function()
    for _, family in ipairs({'Microsoft YaHei', 'Arial'}) do
        for _, border in ipairs({0, 1, 2}) do
            restart()
            load(full_library(), {show = true, area = 25, density = 100, fontSize = 64, fontFamily = family, bold = true, borderStyle = border})
            local result = real_bounds()
            require_true(result.y0 >= 0 and result.y1 <= 180, 'native glyphs exceed selected quarter-screen region')
        end
    end
end)
check('speed synchronization uses video time once at double playback speed', function()
    restart(); fixture_properties.speed = 2
    load({comment(0, '同步')}, {show = true, speed = 1, speedSyncPlayback = true})
    fixture_properties['time-pos'] = 4; render()
    local synchronized = visible_x()
    require_true(synchronized ~= nil, 'double speed expired comments twice')
    load({comment(0, '同步')}, {show = true, speed = 1, speedSyncPlayback = true}, 2)
    fixture_properties.speed = 1; fixture_properties['time-pos'] = 4; render()
    require_true(math.abs(visible_x() - synchronized) < 0.01, 'synchronized mode multiplied playback speed twice')
end)
check('unsynchronized motion advances equally after one real second at one and two playback speed', function()
    restart(); fixture_properties.speed = 1
    load({comment(0, '相同速度')}, {show = true, speedSyncPlayback = false})
    fixture_properties['time-pos'] = 1; render(); local one = visible_x()
    restart(); fixture_properties.speed = 2
    load({comment(0, '相同速度')}, {show = true, speedSyncPlayback = false})
    fixture_properties['time-pos'] = 2; render()
    require_true(math.abs(visible_x() - one) < 0.01, 'unsynchronized speed still follows playback multiplier')
end)
check('unsynchronized rate changes preserve positions and immediately compensate later motion', function()
    restart(); fixture_properties.speed = 1
    load({comment(0, '变速')}, {show = true, speedSyncPlayback = false})
    fixture_properties['time-pos'] = 2; render(); local before = visible_x()
    fixture_properties.speed = 2
    require_true(type(fixture_observers.speed) == 'function', 'playback speed is not observed')
    fixture_observers.speed()
    require_true(math.abs(visible_x() - before) < 0.01, 'rate change jumped the active comment')
    fixture_properties['time-pos'] = 4; render(); local after = visible_x()
    fixture_properties.speed = 1; fixture_observers.speed()
    fixture_properties['time-pos'] = 5; render(); local later = visible_x()
    require_true(math.abs((before - after) - (after - later)) < 0.02, 'rate compensation is not continuous')
end)
check('unsynchronized comments appear at media timestamps and pause and seek retain ownership', function()
    restart(); fixture_properties.speed = 2
    load({comment(4, '时点')}, {show = true, speedSyncPlayback = false})
    fixture_properties['time-pos'] = 3; render(); require_true(not overlay.data:find('时点', 1, true))
    fixture_properties['time-pos'] = 4; render(); require_true(overlay.data:find('时点', 1, true))
    local paused = visible_x()
    fixture_properties.pause = true; sync_timer(); render(); render()
    require_true(not timer.enabled and math.abs(visible_x() - paused) < 0.01, 'paused animation moved or timer resumed')
    fixture_properties['time-pos'] = 12; fire('seek'); require_true(overlay.data:find('时点', 1, true), 'paused seek cannot reconstruct compensated comment')
    fixture_properties['time-pos'] = 1; fire('seek'); require_true(not overlay.data:find('时点', 1, true), 'backward seek kept a future comment')
    fire('end-file'); fixture_properties.speed = 1
    if fixture_observers.speed then fixture_observers.speed() end
    require_true(#comments == 0 and overlay.removed and not timer.enabled, 'late rate callback touched an ended file')
end)
check('unsynchronized slow comments survive beyond sixteen media seconds and expire at the actual end', function()
    restart(); fixture_properties.speed = 2
    load({comment(0, '长时长')}, {show = true, speed = 0.5, speedSyncPlayback = false})
    fixture_properties['time-pos'] = 20; render()
    require_true(overlay.data:find('长时长', 1, true), 'hardcoded sixteen-second lookup loses compensated comments')
    local expiry = layout[1].duration * fixture_properties.speed + 1
    fixture_properties['time-pos'] = expiry; render()
    require_true(not overlay.data:find('长时长', 1, true), 'expired compensated comment remains')
end)
check('invalid new preferences fall back without hiding valid default comments', function()
    restart()
    load({comment(0, '默认')}, {show = true, opacity = 'invalid', fontFamily = 42, borderStyle = -1, densityMode = 99, bold = 'true',
        scaleWithWindow = 'false', preventOverlap = 'false', speedSyncPlayback = 'false'})
    require_true(overlay.data:find('默认', 1, true))
    require_true(overlay.data:find('\\fnMicrosoft YaHei Semibold\\fs', 1, true) and overlay.data:find('\\b0', 1, true),
        'invalid font/bold did not use defaults')
    require_true(overlay.data:find('\\alpha&H33&', 1, true), 'invalid opacity did not fall back to 80%')
    require_true(options.borderStyle == 1 and options.densityMode == 0 and options.scaleWithWindow == true
        and options.preventOverlap == true and options.speedSyncPlayback == true, 'invalid new preferences changed defaults')
end)
check('fixed pixel text recovers after a tiny window has no room for one safe lane', function()
    restart(); fixture_canvas = {160,90}
    load({comment(0,'小窗恢复')}, {show=true,scaleWithWindow=false,fontSize=64,area=25})
    require_true(#layout == 0 and overlay.removed, 'tiny fixed pixel lane overflows the region')
    fixture_canvas = {1280,720}; fire('seek')
    require_true(#layout == 1 and not overlay.removed, 'enlarging the tiny window never recovers a lane')
end)
check('safe mode keeps real bold emoji glyphs from intersecting a neighboring fixed lane', function()
    restart()
    load({comment(0,'MW国😀',5),comment(0,'MW国😀',5)}, {show=true,bold=true,borderStyle=1,densityMode=1,fontSize=36,area=100})
    require_true(#layout == 2)
    local bounds = {}
    for data in overlay.data:gmatch('[^\n]+') do
        bounds[#bounds + 1] = real_bounds((data:gsub('\\clip%([^)]*%)', '')))
    end
    require_true(#bounds == 2 and bounds[1].y1 <= bounds[2].y0, 'tight lanes overlap actual bold/fallback glyphs')
end)
check('compensated rate changes preserve safe visible survivors until their actual duration ends', function()
    restart(); fixture_properties.speed=1
    load({comment(0,'Keep',5),comment(7,'Later',5)}, {show=true,speedSyncPlayback=false,fontSize=64,area=25,density=40})
    fixture_properties['time-pos']=5; render()
    require_true(overlay.data:find('Keep',1,true))
    fixture_properties.speed=10; fixture_observers.speed()
    require_true(overlay.data:find('Keep',1,true), 'new schedule removed a surviving comment')
    fixture_properties['time-pos']=9; render()
    require_true(overlay.data:find('Keep',1,true), 'compensated survivor disappeared before six real seconds')
    require_true(not overlay.data:find('Later',1,true), 'later comment overlaps the occupied fixed lane')
    fixture_properties['time-pos']=15; render()
    require_true(not overlay.data:find('Keep',1,true), 'survivor remains at duration boundary')
end)
check('fixed pixel shrink retains the full real glyph before deferred planning including diagonal shadow', function()
    for _, style in ipairs({0,1,2}) do
        restart(); fixture_properties['time-pos'] = 1
        load({comment(0,'完整字形😀',5)}, {show=true,fontSize=36,area=100,scaleWithWindow=false,borderStyle=style})
        local original_rebuild, rebuilds = rebuild, 0
        rebuild = function(...) rebuilds = rebuilds + 1; return original_rebuild(...) end
        fixture_canvas = {640,360}; render()
        rebuild = original_rebuild
        require_true(rebuilds == 0 and pending_resize ~= nil, 'fixed font resize scans the full library before settle')
        require_true(math.abs(visual_font_pixels()-36)<0.01, 'shrink changed requested physical pixel size')
        local clipped = real_bounds()
        local unclipped = real_bounds((overlay.data:gsub('\\clip%([^)]*%)', '')))
        require_true(math.abs(clipped.y0-unclipped.y0)<=1 and math.abs(clipped.y1-unclipped.y1)<=1,
            'old lane clip cuts a resized glyph or diagonal shadow')
    end
end)
check('fixed pixel shrink immediately separates visible rows and hides lines outside the region', function()
    restart(); fixture_properties['time-pos']=1
    load({comment(0,'第一行😀',5),comment(0,'第二行😀',5),comment(0,'第三行😀',5)},
        {show=true,fontSize=36,area=25,scaleWithWindow=false,bold=true,borderStyle=2})
    fixture_canvas={640,360}; render()
    require_true(overlay.data:find('第一行',1,true), 'safe resized first row was lost')
    require_true(not overlay.data:find('第二行',1,true), 'out-of-area row remains partially clipped instead of hidden')
    local visible = real_bounds()
    require_true(visible.y0>=0 and visible.y1<=180, 'resized visible row escapes the selected region')
    load({comment(0,'第一行😀',5),comment(0,'第二行😀',5)},
        {show=true,fontSize=36,area=100,scaleWithWindow=false,bold=true,borderStyle=2}, 2)
    fixture_canvas={1280,720}; fire('seek')
    fixture_canvas={640,360}; render()
    local bounds={}
    for data in overlay.data:gmatch('[^\n]+') do
        local clipped=real_bounds(data)
        local full=real_bounds((data:gsub('\\clip%([^)]*%)','')))
        require_true(math.abs(clipped.y0-full.y0)<=1 and math.abs(clipped.y1-full.y1)<=1, 'one resized row is clipped')
        bounds[#bounds+1]=full
    end
    require_true(#bounds==2 and bounds[1].y1<=bounds[2].y0, 'resized rows overlap before deferred planning')
end)
check('same-file appearance retransmission preserves compensated positions across multiple playback rates', function()
    restart(); fixture_properties.speed=1
    load({comment(0,'透明度不移动')}, {show=true,speedSyncPlayback=false})
    fixture_properties['time-pos']=2; render()
    fixture_properties.speed=2; fixture_observers.speed()
    fixture_properties['time-pos']=layout[1].duration + 2; render()
    local before=visible_x()
    load({comment(0,'透明度不移动')}, {show=true,speedSyncPlayback=false,opacity=35}, 2)
    require_true(math.abs(before-visible_x())<0.01, 'appearance reload resets the compensated clock')
    local first_alpha=overlay.data:match('\\alpha&H(%x+)&')
    require_true(first_alpha=='A6', 'new opacity was not applied')
    load({comment(0,'滚动连续')}, {show=true,speedSyncPlayback=false}, 3)
    local position=visible_x()
    load({comment(0,'滚动连续')}, {show=true,speedSyncPlayback=false,opacity=85}, 4)
    require_true(math.abs(visible_x()-position)<0.01, 'data/filter replacement rewinds active scrolling')
end)
check('same-file appearance retransmission never revives an expired compensated comment', function()
    restart(); fixture_properties.speed=1
    load({comment(0,'不能复活')}, {show=true,speedSyncPlayback=false})
    fixture_properties['time-pos']=layout[1].duration + 1; render()
    require_true(not overlay.data:find('不能复活',1,true), 'comment has not reached its original expiry')
    fixture_properties.speed=2; fixture_observers.speed()
    fixture_properties['time-pos']=12; render()
    require_true(not overlay.data:find('不能复活',1,true))
    load({comment(0,'不能复活')}, {show=true,speedSyncPlayback=false,opacity=50}, 2)
    require_true(not overlay.data:find('不能复活',1,true), 'opacity reload revives an expired comment')
end)
check('fixed pixel resize checks only visible scroll collisions until the deferred full rebuild', function()
    restart(); fixture_properties['time-pos']=0
    load({comment(0,'AAAA'),comment(1,'BBBB')},
        {show=true,fontSize=64,area=25,scaleWithWindow=false,preventOverlap=true})
    fixture_properties['time-pos']=2; render()
    fixture_canvas={1280,1440}; render()
    local count=0
    for _ in overlay.data:gmatch('[^\n]+') do count=count+1 end
    require_true(count==1, 'resize leaves temporarily intersecting scroll comments visible')
    load({comment(0,'AAAA'),comment(1,'BBBB')},
        {show=true,fontSize=64,area=25,scaleWithWindow=false,preventOverlap=false}, 2)
    fixture_canvas={1280,720}; fire('seek')
    fixture_canvas={1280,1440}; render()
    count=0
    for _ in overlay.data:gmatch('[^\n]+') do count=count+1 end
    require_true(count==2, 'resize enforces overlap prevention when the user turned it off')
end)
check('sync mode and file changes deliberately reset compensated clocks without preserving old owners', function()
    restart(); fixture_properties.speed=1
    load({comment(0,'换模式')}, {show=true,speedSyncPlayback=false})
    fixture_properties['time-pos']=2; render()
    fixture_properties.speed=2; fixture_observers.speed()
    fixture_properties['time-pos']=layout[1].duration + 2; render()
    require_true(overlay.data:find('换模式',1,true), 'mixed rate comment is not active')
    load({comment(0,'换模式')}, {show=true,speedSyncPlayback=true}, 2)
    require_true(not overlay.data:find('换模式',1,true), 'switch to synchronized motion keeps compensated time')
    load({comment(0,'换模式')}, {show=true,speedSyncPlayback=false}, 3)
    require_true(overlay.data:find('换模式',1,true), 'switch back did not start a new compensated owner')
    restart(); fixture_properties.speed=2; fixture_properties['time-pos']=10
    load({comment(0,'新文件')}, {show=true,speedSyncPlayback=false})
    require_true(overlay.data:find('新文件',1,true), 'previous file retained speed history')
end)
check('same-file clear and replacement preserve compensated time while old data and overlay are removed', function()
    restart(); fixture_properties.speed=1
    load({comment(0,'替换来源')}, {show=true,speedSyncPlayback=false})
    fixture_properties['time-pos']=2; render()
    fixture_properties.speed=2; fixture_observers.speed()
    fixture_properties['time-pos']=8; render(); local before=visible_x()
    call('momoka-danmaku-clear',tostring(serial),'2')
    require_true(#comments==0 and #layout==0 and overlay.removed and not timer.enabled, 'clear retains the old library')
    load({comment(0,'替换来源')}, {show=true,speedSyncPlayback=false}, 3)
    require_true(math.abs(visible_x()-before)<0.01, 'same-file clear rewinds playback-rate history')
end)
local function exact_scroll_x(position)
    local entry = layout[1]
    return overlay.res_x - (motion_time(position) - entry.start) * (overlay.res_x + entry.width) / entry.duration
end
local function advance_frame(now, position)
    fixture_clock = now
    if position ~= nil then fixture_properties['time-pos'] = position end
    timer.callback()
    return visible_x()
end
check('60 Hz scroll advances on every frame between 24 fps media clock samples without reversing', function()
    restart(); load({comment(0, '连续移动')})
    local previous = visible_x()
    for frame = 1, 30 do
        local now = frame / 60
        local position = math.floor(now * 24 + 0.000001) / 24
        local current = advance_frame(now, position)
        require_true(current and current < previous - 0.01,
            'scroll stalled or moved backwards at display frame ' .. frame)
        previous = current
    end
end)
check('scroll interpolation survives one tenth second between media samples', function()
    restart(); load({comment(0, '稀疏时钟')})
    local previous = visible_x()
    for frame = 1, 30 do
        local now = frame / 60
        local position = math.floor(now * 10 + 0.000001) / 10
        local current = advance_frame(now, position)
        require_true(current and current < previous - 0.01,
            'sparse media sample stalled or reversed scrolling at display frame ' .. frame)
        previous = current
    end
end)
for _, refresh in ipairs({60, 120, 240}) do
check(tostring(refresh) .. ' Hz scrolling keeps evenly spaced positions between 24 fps media samples', function()
    restart(); load({comment(0, '匀速逐帧移动')})
    change_property('display-fps', refresh)
    require_true(math.abs(timer.timeout - 1 / refresh) < 0.000001, 'animation cannot follow the selected display rate')
    local entry = layout[1]
    local expected = (overlay.res_x + entry.width) / entry.duration / refresh
    local previous = visible_x()
    for frame = 1, refresh do
        local now = frame / refresh
        local sampled = math.floor(now * 24 + 0.000001) / 24
        local current = advance_frame(now, sampled)
        local distance = previous - current
        -- Allow the bounded clock correction and the ASS coordinate's 0.01-unit rounding.
        require_true(distance > 0 and math.abs(distance - expected) <= expected * 0.06 + 0.02,
            'uneven scrolling at display frame ' .. frame .. ': distance=' .. tostring(distance)
                .. ', expected=' .. tostring(expected))
        previous = current
    end
end)
end
for _, regression in ipairs({0.002, 0.04}) do
check(tostring(regression * 1000) .. ' ms media sample regression cannot rewind or jerk scrolling', function()
    restart(); load({comment(0, '采样回退仍连续移动')})
    local previous
    for frame = 0, 60 do
        local now = frame / 60
        previous = advance_frame(now, math.floor(now * 24 + 0.000001) / 24)
    end
    local entry = layout[1]
    local expected = (overlay.res_x + entry.width) / entry.duration / 60
    for frame = 61, 66 do
        local now = frame / 60
        local sampled = frame == 61 and 1 - regression or math.floor(now * 24 + 0.000001) / 24
        local current = advance_frame(now, sampled)
        local distance = previous - current
        require_true(distance > 0 and math.abs(distance - expected) <= expected * 0.06 + 0.02,
            'small media regression snapped or stalled scrolling at frame ' .. frame
                .. ': distance=' .. tostring(distance) .. ', expected=' .. tostring(expected))
        previous = current
    end
end)
end
for _, property in ipairs({'pause', 'paused-for-cache', 'core-idle'}) do
check(property .. ' freezes the motion clock and resumes without charging the stopped interval', function()
    restart(); load({comment(0, '冻结恢复')})
    advance_frame(0.05, 0)
    change_property(property, true)
    local stopped = visible_x()
    require_true(not timer.enabled, property .. ' leaves the animation timer running')
    advance_frame(2.05, 0)
    require_true(math.abs(visible_x() - stopped) < 0.01, property .. ' allows wall time to move a comment')
    change_property(property, false)
    require_true(timer.enabled, property .. ' does not resume the animation timer')
    local resumed = visible_x()
    local current = advance_frame(2.05 + 1 / 60, 0)
    require_true(current < resumed - 0.01 and resumed - current < 10,
        property .. ' resumes with a stopped-time jump or no movement')
end)
end
check('seek and playback restart anchor scrolling to the selected media position', function()
    restart(); load({comment(0, '重新定位')})
    advance_frame(0.1, 0.08)
    fixture_properties['time-pos'] = 3.5; fire('seek')
    require_true(math.abs(visible_x() - exact_scroll_x(3.5)) < 0.02, 'forward seek retained interpolation debt')
    fixture_clock = 1; fixture_properties['time-pos'] = 0.5; fire('seek')
    require_true(math.abs(visible_x() - exact_scroll_x(0.5)) < 0.02, 'backward seek retained later motion')
    advance_frame(1.05, 0.5)
    fixture_clock = 2; fixture_properties['time-pos'] = 1.5; fire('playback-restart')
    require_true(math.abs(visible_x() - exact_scroll_x(1.5)) < 0.02, 'playback restart retained a stale clock anchor')
    change_property('pause', true)
    fixture_properties['time-pos'] = 2.5; fire('seek')
    require_true(math.abs(visible_x() - exact_scroll_x(2.5)) < 0.02, 'paused seek did not render its exact position')
end)
check('playback speed changes keep interpolated positions continuous in both synchronization modes', function()
    for _, synchronized in ipairs({true, false}) do
        restart(); fixture_properties.speed = 1
        load({comment(0, '变速平滑')}, {show = true, speedSyncPlayback = synchronized})
        local before = advance_frame(0.02, 0)
        change_property('speed', 2)
        require_true(math.abs(visible_x() - before) < 0.02, 'speed change jumped an interpolated comment')
        local after = advance_frame(0.02 + 1 / 60, 0)
        local first = layout[1]
        local expected = (overlay.res_x + first.width) / first.duration / 60 * (synchronized and 2 or 1)
        require_true(math.abs((before - after) - expected) < 0.05,
            'interpolation applied the playback speed incorrectly for sync=' .. tostring(synchronized))
    end
end)
check('end and new file discard the preceding interpolated motion owner', function()
    restart(); load({comment(0, '旧片时钟')})
    advance_frame(0.1, 0.08)
    fire('end-file')
    require_true(overlay.removed and not timer.enabled, 'end-file retains interpolated drawing')
    fixture_clock = 3
    fixture_properties['time-pos'] = 0
    fire('start-file'); fire('file-loaded')
    load({comment(0, '新片时钟')})
    require_true(math.abs(visible_x() - exact_scroll_x(0)) < 0.02, 'new file retained the old interpolation anchor')
    local previous = visible_x()
    require_true(advance_frame(3 + 1 / 60, 0) < previous - 0.01, 'new file cannot start smooth movement')
end)
check('animation cadence follows high refresh displays with safe defaults and a 480 Hz ceiling', function()
    restart(); load({comment(0, '刷新率')})
    local cases = {
        {display = 60, estimated = 120, expected = 60},
        {display = 120, estimated = 60, expected = 120},
        {display = 144, expected = 144},
        {display = 240, expected = 240},
        {display = 360, expected = 360},
        {display = 480, expected = 480},
        {display = 1000, expected = 480},
        {display = 59.94, expected = 59.94},
        {display = 0, estimated = 120, expected = 120},
        {display = -1, estimated = 0, expected = 60},
        {display = math.huge, estimated = 0 / 0, expected = 60},
        {expected = 60},
    }
    for index, entry in ipairs(cases) do
        fixture_properties['display-fps'], fixture_properties['estimated-display-fps'] = entry.display, entry.estimated
        change_property('estimated-display-fps', entry.estimated)
        change_property('display-fps', entry.display)
        require_true(math.abs(timer.timeout - 1 / entry.expected) < 0.000001,
            'wrong refresh interval for display case ' .. index)
        require_true(timer.enabled, 'changing display refresh rate stopped active animation')
    end
end)
check('missing media samples stop extrapolation after a quarter second and recover without reversing', function()
    restart(); load({comment(0, '缺采样边界')})
    local previous = visible_x()
    for frame = 1, 15 do
        local current = advance_frame(frame / 60, 0)
        require_true(current <= previous, 'missing media samples moved a comment backwards')
        previous = current
    end
    local bounded = visible_x()
    require_true(math.abs(bounded - exact_scroll_x(0.25)) < 0.02, 'extrapolation did not stop at its lead limit')
    for _, now in ipairs({0.5, 1, 2}) do
        require_true(math.abs(advance_frame(now, 0) - bounded) < 0.01, 'unreported stall lets comments run away')
    end
    local recovering = advance_frame(2 + 1 / 60, 0.2)
    require_true(recovering < bounded - 0.01, 'new media samples did not recover smooth movement')
    require_true(advance_frame(2 + 2 / 60, 0.2) < recovering - 0.01, 'recovered clock stalled between samples')
end)
check('same-file appearance and replacement transfers retain an interpolated position between media samples', function()
    for _, synchronized in ipairs({true, false}) do
        restart(); load({comment(0, '重传保持')}, {show = true, speedSyncPlayback = synchronized})
        local before = advance_frame(0.05, 0)
        load({comment(0, '重传保持')}, {show = true, speedSyncPlayback = synchronized, opacity = 35}, 2)
        require_true(math.abs(visible_x() - before) < 0.01, 'appearance transfer lost an interpolated position')
        call('momoka-danmaku-clear', tostring(serial), '3')
        load({comment(0, '重传保持')}, {show = true, speedSyncPlayback = synchronized}, 4)
        require_true(math.abs(visible_x() - before) < 0.01, 'replacement transfer lost an interpolated position')
        require_true(advance_frame(0.05 + 1 / 60, 0) < before - 0.01, 'replacement transfer cannot continue smooth movement')
    end
end)
check('display refresh changes preserve a paused clock and resume at the new interval', function()
    restart(); load({comment(0, '暂停刷新率')})
    advance_frame(0.05, 0)
    change_property('pause', true)
    local stopped = visible_x()
    fixture_clock = 2
    change_property('display-fps', 120)
    require_true(not timer.enabled and math.abs(timer.timeout - 1 / 120) < 0.000001,
        'refresh update resumed a paused timer or lost the new interval')
    require_true(math.abs(visible_x() - stopped) < 0.01, 'refresh update advanced a paused comment')
    change_property('pause', false)
    local resumed = visible_x()
    require_true(timer.enabled and math.abs(timer.timeout - 1 / 120) < 0.000001)
    require_true(advance_frame(2 + 1 / 120, 0) < resumed - 0.01, 'resumed clock ignored the display interval')
end)
check('scrolling enables display cadence without enabling interpolation or changing audio settings', function()
    restart(); fixture_properties['video-sync'] = 'audio'
    fixture_properties.interpolation = false
    fixture_properties['audio-spdif'] = 'ac3,dts'
    load({comment(0, '显示节拍')})
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'scrolling remains limited to source video frames')
    require_true(fixture_properties.interpolation == false and fixture_properties['audio-spdif'] == 'ac3,dts',
        'display cadence altered interpolation or passthrough')
    change_property('pause', true)
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'pause churned the display clock')
    change_property('pause', false)
    load({comment(0, '显示节拍')}, {show=false}, 2)
    require_true(fixture_properties['video-sync'] == 'audio', 'hiding comments did not restore the original clock')
end)
check('clear, end, new file and shutdown release only their owned display cadence', function()
    for _, boundary in ipairs({'clear', 'end-file', 'start-file', 'shutdown'}) do
        restart(); fixture_properties['video-sync'] = 'audio'
        load({comment(0, '归还时钟')})
        require_true(fixture_properties['video-sync'] == 'display-vdrop')
        if boundary == 'clear' then call('momoka-danmaku-clear', tostring(serial), '2') else fire(boundary) end
        require_true(fixture_properties['video-sync'] == 'audio', boundary .. ' left a temporary clock behind')
    end
end)
check('fixed, empty and hidden libraries do not take over display cadence', function()
    for _, entry in ipairs({{entries={comment(0,'顶部',5)}}, {entries={}}, {entries={comment(0,'隐藏')},show=false}}) do
        restart(); fixture_properties['video-sync'] = 'audio'
        load(entry.entries, {show=entry.show ~= false})
        require_true(fixture_properties['video-sync'] == 'audio', 'non-scrolling library changed display cadence')
    end
end)
check('existing display modes, interpolation and SVP retain their temporal policy', function()
    for _, value in ipairs({'display-resample','display-vdrop','display-tempo','desync'}) do
        restart(); fixture_properties['video-sync'] = value
        load({comment(0, '已有同步')}); fire('end-file')
        require_true(fixture_properties['video-sync'] == value, 'clobbered existing mode ' .. value)
    end
    restart(); fixture_properties['video-sync'] = 'audio'; fixture_properties.interpolation = true
    load({comment(0, '已有插值')})
    require_true(fixture_properties['video-sync'] == 'audio', 'overrode explicit interpolation policy')
    for _, filter in ipairs({{name='vapoursynth'}, {name='lavfi',label='svp'}}) do
        restart(); fixture_properties['video-sync'] = 'audio'; fixture_properties.vf = {filter}
        load({comment(0, 'SVP')})
        require_true(fixture_properties['video-sync'] == 'audio', 'overrode SVP timing')
    end
end)
check('a user clock change wins until the next file and cannot be rolled back by clear', function()
    restart(); fixture_properties['video-sync'] = 'audio'; load({comment(0,'用户更改')})
    change_property('video-sync', 'display-resample')
    change_property('video-sync', 'audio')
    load({comment(0,'重传')}, {show=true,opacity=35}, 2)
    require_true(fixture_properties['video-sync'] == 'audio', 'appearance reload overrode the user clock')
    call('momoka-danmaku-clear', tostring(serial), '3')
    require_true(fixture_properties['video-sync'] == 'audio', 'clear restored a stale clock')
    restart(); fixture_properties['video-sync'] = 'audio'; load({comment(0,'下一片')})
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'next file retained old suppression')
end)
check('enabling interpolation or SVP releases cadence and removing them can reacquire it', function()
    for _, change in ipairs({{name='interpolation',on=true,off=false}, {name='vf',on={{name='vapoursynth'}},off={}}}) do
        restart(); fixture_properties['video-sync'] = 'audio'; load({comment(0,'外部时序')})
        change_property(change.name, change.on)
        require_true(fixture_properties['video-sync'] == 'audio', 'external timing did not release cadence')
        change_property(change.name, change.off)
        require_true(fixture_properties['video-sync'] == 'display-vdrop', 'cadence did not recover')
    end
end)
check('rejected display cadence writes do not claim ownership or break later rendering', function()
    restart(); fixture_properties['video-sync'] = 'audio'; fixture_properties['fixture-reject-video-sync'] = true
    load({comment(0,'拒绝写入')})
    require_true(fixture_properties['video-sync'] == 'audio' and overlay.data:find('拒绝写入',1,true),
        'rejected clock write stopped rendering or fabricated success')
    fire('end-file')
    require_true(fixture_properties['video-sync'] == 'audio', 'failed acquisition was restored as owned')
end)
check('asynchronous drawing keeps one native request in flight and coalesces to the latest frame', function()
    restart(); load({comment(0,'异步最新帧')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        advance_frame(0.02,0); local first = overlay.data
        for frame=2,8 do advance_frame(frame*0.02,frame*0.02) end
        require_true(#fixture_async_requests == 1 and #fixture_async_waiting == 1, 'drawing blocks or queues every frame')
        local latest = overlay.data
        require_true(latest ~= first)
        fixture_complete_async(true)
        require_true(#fixture_async_requests == 2 and fixture_async_requests[2].data == latest, 'queued an obsolete position')
        fixture_complete_async(true)
        require_true(#fixture_async_waiting == 0, 'completed drawing remains in flight')
    end)
    fixture_async_defer = false
    while #fixture_async_waiting > 0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('clear and file replacement discard queued drawing without reviving the old library', function()
    restart(); load({comment(0,'旧异步帧')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        advance_frame(0.02,0); advance_frame(0.04,0)
        call('momoka-danmaku-clear',tostring(serial),'2')
        fixture_complete_async(true)
        require_true(#fixture_async_requests == 2 and fixture_async_requests[2].format == 'none', 'clear submitted an obsolete queued frame')
        fixture_complete_async(true)
        require_true(overlay.removed and #fixture_async_waiting == 0, 'clear revived an old overlay')
        load({comment(0,'待换片')},nil,3); advance_frame(0.06,0)
        fire('end-file'); fire('start-file'); fire('file-loaded')
        load({comment(0,'新异步帧')},nil,1)
        fixture_complete_async(true)
        local latest=fixture_async_requests[#fixture_async_requests]
        require_true(latest.data:find('新异步帧',1,true) and not latest.data:find('待换片',1,true), 'old callback republished preceding file')
        fixture_complete_async(true)
    end)
    fixture_async_defer = false
    while #fixture_async_waiting > 0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('failed asynchronous drawing releases its slot and a later frame retries', function()
    restart(); load({comment(0,'异步恢复')})
    fixture_async_requests = {}; fixture_async_fail = true
    advance_frame(0.02,0)
    fixture_async_fail = false
    advance_frame(0.04,0)
    require_true(#fixture_async_requests == 2 and #fixture_async_waiting == 0 and not overlay.removed, 'rejected drawing wedged the animation')
end)
check('failed clear removal retries once without waiting for a stopped animation timer', function()
    restart(); load({comment(0,'清除重试')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        call('momoka-danmaku-clear',tostring(serial),'2')
        fixture_complete_async(false)
        require_true(#fixture_async_requests==2 and #fixture_async_waiting==1, 'failed clear never retried')
        fixture_complete_async(true)
        require_true(overlay.removed and not timer.enabled and not draw_busy, 'successful retry left old glyphs')
    end)
    fixture_async_defer = false
    while #fixture_async_waiting>0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('permanent clear failure is bounded and a fresh file replaces the failed removal', function()
    restart(); load({comment(0,'有界清除')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        call('momoka-danmaku-clear',tostring(serial),'2')
        fixture_complete_async(false); fixture_complete_async(false)
        require_true(#fixture_async_requests==2 and #fixture_async_waiting==0 and not draw_busy, 'clear retry is unbounded')
        fire('start-file'); fire('file-loaded'); load({comment(0,'清除失败后的新片')})
        fixture_complete_async(true)
        local latest=fixture_async_requests[#fixture_async_requests]
        require_true(latest.data:find('清除失败后的新片',1,true), 'new file was hidden by failed old clear')
        fixture_complete_async(true)
    end)
    fixture_async_defer = false
    while #fixture_async_waiting>0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('a pending new draw wins over a failed preceding clear retry', function()
    restart(); load({comment(0,'旧片清除')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        call('momoka-danmaku-clear',tostring(serial),'2')
        fire('start-file'); fire('file-loaded'); load({comment(0,'后继绘制')})
        fixture_complete_async(false)
        require_true(#fixture_async_requests==2 and fixture_async_requests[2].data:find('后继绘制',1,true),
            'old clear retry replaced the successor draw')
        fixture_complete_async(true)
        require_true(not overlay.removed and #fixture_async_waiting==0)
    end)
    fixture_async_defer = false
    while #fixture_async_waiting>0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('shutdown removes synchronously and late drawing callbacks cannot revive the overlay', function()
    restart(); load({comment(0,'退出清除')})
    fixture_async_requests = {}; fixture_async_defer = true
    local ok, failure = pcall(function()
        advance_frame(0.02,0)
        fire('shutdown')
        require_true(overlay.removed and not timer.enabled, 'shutdown left cleanup waiting on an asynchronous callback')
        fixture_complete_async(false)
        require_true(#fixture_async_requests==1 and #fixture_async_waiting==0, 'shutdown callback submitted another overlay')
    end)
    fixture_async_defer = false
    while #fixture_async_waiting>0 do fixture_complete_async(true) end
    require_true(ok, failure)
end)
check('failed timing choices retain the old owner until the host transaction finishes', function()
    restart(); fixture_properties['video-sync']='audio'; load({comment(0,'失败选择')})
    change_property('user-data/momoka-danmaku-cadence-pending',true)
    change_property('user-data/momoka-danmaku-cadence-blocked',true)
    require_true(display_cadence~=nil, 'pending user operation discarded restoration ownership')
    change_property('user-data/momoka-danmaku-cadence-blocked',false)
    change_property('user-data/momoka-danmaku-cadence-pending',false)
    call('momoka-danmaku-clear',tostring(serial),'2')
    require_true(fixture_properties['video-sync']=='audio', 'rejected selection left temporary timing unowned')
end)
check('clear during a pending timing choice restores only after a failed choice settles', function()
    for _, success in ipairs({false,true}) do
        restart(); fixture_properties['video-sync']='audio'; load({comment(0,'交接时清除')})
        change_property('user-data/momoka-danmaku-cadence-pending',true)
        change_property('user-data/momoka-danmaku-cadence-blocked',true)
        call('momoka-danmaku-clear',tostring(serial),'2')
        require_true(display_cadence~=nil and fixture_properties['video-sync']=='display-vdrop', 'clear raced a native selection')
        if not success then change_property('user-data/momoka-danmaku-cadence-blocked',false) end
        change_property('user-data/momoka-danmaku-cadence-pending',false)
        require_true(display_cadence==nil and fixture_properties['video-sync']==(success and 'display-vdrop' or 'audio'),
            'settled transaction restored the wrong timing owner')
    end
end)
check('native string no flags allow cadence and preserve restoration after a failed host selection', function()
    restart(); fixture_properties['video-sync']='audio'
    fixture_properties['user-data/momoka-danmaku-cadence-pending']='no'
    fixture_properties['user-data/momoka-danmaku-cadence-blocked']='no'
    load({comment(0,'原生字符串标记')})
    require_true(fixture_properties['video-sync']=='display-vdrop', 'native string no was treated as a true flag')
    change_property('user-data/momoka-danmaku-cadence-pending','yes')
    change_property('user-data/momoka-danmaku-cadence-blocked','yes')
    require_true(display_cadence~=nil, 'native pending string discarded ownership')
    change_property('user-data/momoka-danmaku-cadence-blocked','no')
    change_property('user-data/momoka-danmaku-cadence-pending','no')
    call('momoka-danmaku-clear',tostring(serial),'2')
    require_true(fixture_properties['video-sync']=='audio', 'native string false flags prevented restoration')
end)
check('a file boundary during a pending selection discards old restore ownership before clearing flags', function()
    restart(); fixture_properties['video-sync']='audio'; load({comment(0,'旧片未决操作')})
    change_property('user-data/momoka-danmaku-cadence-pending','yes')
    change_property('user-data/momoka-danmaku-cadence-blocked','yes')
    fixture_properties['video-sync']='display-vdrop'
    fire('start-file')
    fixture_observers['user-data/momoka-danmaku-cadence-pending']()
    require_true(display_cadence==nil and fixture_properties['video-sync']=='display-vdrop',
        'old pending restoration overwrote the new file timing')
end)
check('display cadence respects an explicit SVP session even before its filter arrives', function()
    restart(); fixture_properties['video-sync']='audio'
    load({comment(0,'SVP预留')},{show=true,preserveVideoSync=true})
    require_true(fixture_properties['video-sync']=='audio', 'claimed SVP timing before filter startup')
end)
check('explicit same-value timing ownership prevents later clear from restoring audio', function()
    restart(); fixture_properties['video-sync']='audio'; load({comment(0,'同值接管')})
    require_true(fixture_properties['user-data/momoka-danmaku-cadence-active'] == true, 'host cannot detect temporary timing owner')
    fixture_properties['user-data/momoka-danmaku-cadence-blocked']=true
    -- The user has explicitly written the same display-vdrop value. Do not rely on an observer event.
    call('momoka-danmaku-clear',tostring(serial),'2')
    require_true(fixture_properties['video-sync']=='display-vdrop', 'clear overwrote explicit same-value timing')
    require_true(fixture_properties['user-data/momoka-danmaku-cadence-active'] == false)
    restart(); fixture_properties['video-sync']='audio'; load({comment(0,'新片重新申请')})
    require_true(fixture_properties['video-sync']=='display-vdrop', 'new file retained preceding timing block')
end)
check('tiny-window lane loss releases display cadence and resizing back reacquires it', function()
    restart(); fixture_properties['video-sync']='audio'
    load({comment(0,'尺寸节拍')},{show=true,fontSize=64,area=25,scaleWithWindow=false})
    fixture_canvas={64,36}; render(true)
    require_true(not has_scrolling and fixture_properties['video-sync']=='audio', 'no-lane resize retained display cadence')
    fixture_canvas={1280,720}; render(true)
    require_true(has_scrolling and fixture_properties['video-sync']=='display-vdrop', 'recovered lane did not reacquire cadence')
end)
check('same-window file handoff keeps the successor timing and discards delayed blocking notifications', function()
    for _, next_mode in ipairs({'audio','display-vdrop'}) do
        restart(); fixture_properties['video-sync']='audio'; load({comment(0,'旧片临时同步')})
        fixture_properties['user-data/momoka-danmaku-cadence-blocked']=true
        fixture_properties['video-sync']=next_mode
        fire('end-file'); fire('start-file'); fire('file-loaded')
        require_true(fixture_properties['video-sync']==next_mode, 'old release overwrote successor timing')
        fixture_observers['user-data/momoka-danmaku-cadence-blocked']('user-data/momoka-danmaku-cadence-blocked',true)
        load({comment(0,'新片重新取得同步')})
        require_true(fixture_properties['video-sync']=='display-vdrop', 'delayed old notification blocked the new file')
    end
end)
local function start_loaded_display(refresh, estimate)
    restart()
    fixture_properties['video-sync'] = 'audio'
    fixture_properties['display-fps'], fixture_properties['container-fps'] = refresh or 170, 25
    fixture_properties['display-sync-active'] = true
    local entries = {}
    for second = 0, 45, 3 do entries[#entries + 1] = comment(second, '滚动弹幕 ' .. second) end
    load(entries)
    change_property('estimated-display-fps', estimate or 110)
end
local function loaded_composition(refresh, estimate)
    start_loaded_display(refresh, estimate)
    fixture_properties['d3d11-output-mode'] = 'composition'
    fixture_properties['d3d11-sync-interval'] = 1
    fixture_properties['display-fps-override'] = refresh or 170
    fixture_clock, fixture_properties['time-pos'] = 1.1, 1.04
end
for _, refresh in ipairs({60, 170}) do
check(refresh .. ' Hz window keeps scrolling above 25 fps through a temporary 40 Hz desktop load', function()
    loaded_composition(refresh, refresh == 170 and 110 or 60)
    render()
    local rate = fixture_properties['display-fps-override']
    change_property('display-fps', rate)
    change_property('estimated-display-fps', rate)
    require_true(fixture_properties['video-sync'] == 'display-vdrop' and rate >= 50 and rate <= 60)
    change_property('estimated-display-fps', 40)
    for frame = 1, 60 do
        local now = 1.1 + frame / 40
        advance_frame(now, math.floor(now * 25) / 25)
    end
    change_property('estimated-display-fps', rate)
    require_true(fixture_properties['video-sync'] == 'display-vdrop',
        'desktop load ended but scrolling is locked to the source video clock')
    require_true(fixture_properties['display-fps-override'] == rate and rate > 40,
        'a second slowdown reduced the working display rate')
    call('momoka-danmaku-clear', tostring(serial), '2')
    require_true(fixture_properties['video-sync'] == 'audio' and fixture_properties['d3d11-sync-interval'] == 1
        and fixture_properties['display-fps-override'] == refresh, 'clear leaked temporary display settings')
end)
end
local function play_at_estimate(estimate, seconds)
    change_property('estimated-display-fps', estimate)
    for _ = 1, seconds * 2 do
        fixture_clock = fixture_clock + 0.5
        fixture_properties['time-pos'] = math.floor(fixture_clock * 25) / 25
        render()
    end
end
local function busy_window_after_smooth_playback()
    loaded_composition(170, 169)
    play_at_estimate(169, 8)
    play_at_estimate(110, 2)
    local reduced = fixture_properties['display-fps-override']
    require_true(reduced >= 50 and reduced <= 60 and fixture_properties['d3d11-sync-interval'] == 3)
    change_property('display-fps', reduced)
    return reduced
end
check('a busy window keeps display repeats when dividing would fall below the video rate', function()
    loaded_composition()
    fixture_properties['container-fps'] = 60
    render()
    require_true(fixture_properties['video-sync'] == 'display-vdrop' and fixture_properties['d3d11-sync-interval'] == 1,
        '60 fps video lost working 110 Hz repeats because a third of 170 Hz was too slow')
end)
local function start_reduced_video(refresh)
    loaded_composition(refresh, 80)
    fixture_properties['container-fps'] = 30
    render()
    local rate = fixture_properties['display-fps-override']
    require_true(rate < refresh and rate > 30, 'fixture failed to divide')
    change_property('display-fps', rate)
    play_at_estimate(rate, 2)
    return rate
end
local function advance_video(rate, seconds)
    local start = fixture_properties['time-pos']
    for i = 1, seconds * 10 do
        fixture_clock = fixture_clock + 0.1
        fixture_properties['time-pos'] = start + i * rate / 10
        render()
    end
end
for _, refresh in ipairs({120, 170}) do
check(refresh .. ' Hz: a divided target cannot cap a 30 fps video after switching to 2x', function()
    start_reduced_video(refresh)
    change_property('speed', 2)
    advance_video(2, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 1 and fixture_properties['display-fps-override'] == refresh,
        '2x now needs 60 Hz, but presentation is still limited to ' .. fixture_properties['display-fps-override'])
    require_true(timer.enabled and overlay.data ~= '', 'no scrolling after the speed change')
    require_true(fixture_properties['video-sync'] == 'audio' and not fixture_properties['user-data/momoka-danmaku-cadence-active'],
        'the temporary clock stayed active without source headroom')
    change_property('speed', 1)
    sync_timer()
    require_true(fixture_properties['video-sync'] == 'audio', 'restored speed restarted a rejected clock')
    call('momoka-danmaku-clear', tostring(serial), '2')
    require_true(fixture_properties['video-sync'] == 'audio' and fixture_properties['d3d11-sync-interval'] == 1,
        'clear left a temporary setting behind')
end)
end
check('a speed change that still leaves headroom keeps divided presentation', function()
    local reduced = start_reduced_video(170)
    change_property('speed', 1.5)
    advance_video(1.5, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 3 and fixture_properties['display-fps-override'] == reduced
        and fixture_properties['video-sync'] == 'display-vdrop', '1.5x lost usable 56 Hz display repeats')
end)
check('a pending timing choice during a speed increase keeps the newer user settings', function()
    local reduced = start_reduced_video(170)
    change_property('user-data/momoka-danmaku-cadence-pending', 'yes')
    change_property('speed', 2)
    advance_video(2, 1)
    require_true(fixture_properties['d3d11-sync-interval'] == 3 and fixture_properties['display-fps-override'] == reduced,
        'speed update crossed the pending handoff')
    fixture_properties['display-fps-override'] = 144
    fixture_properties['d3d11-sync-interval'] = 2
    change_property('video-sync', 'display-resample')
    change_property('user-data/momoka-danmaku-cadence-blocked', 'yes')
    change_property('user-data/momoka-danmaku-cadence-pending', 'no')
    advance_video(2, 1)
    require_true(fixture_properties['d3d11-sync-interval'] == 2 and fixture_properties['display-fps-override'] == 144
        and fixture_properties['video-sync'] == 'display-resample', 'speed guard overwrote the user timing choice')
end)
check('a declined handoff cannot hide a speed increase from the divided clock', function()
    start_reduced_video(170)
    change_property('user-data/momoka-danmaku-cadence-pending', 'yes')
    change_property('speed', 2)
    advance_video(2, 1)
    change_property('user-data/momoka-danmaku-cadence-pending', 'no')
    advance_video(2, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 1 and fixture_properties['display-fps-override'] == 170,
        'rejected timing choice left a stale cap')
end)
check('an interrupted fast-forward must not suppress the divided clock', function()
    start_reduced_video(170)
    for _, event in ipairs({'pause', 'paused-for-cache', 'seek'}) do
        change_property('speed', 2)
        advance_video(2, 0.7)
        if event == 'seek' then fire('seek') else
            change_property(event, true)
            fixture_clock = fixture_clock + 10
            change_property(event, false)
        end
        advance_video(2, 0.6)
        change_property('speed', 1)
        advance_video(1, 1.2)
        require_true(fixture_properties['d3d11-sync-interval'] == 3 and fixture_properties['video-sync'] == 'display-vdrop',
            event .. ' charged interrupted fast-forward time')
    end
end)
check('a stale high estimate cannot conceal insufficient divided headroom at 2x', function()
    start_reduced_video(170)
    change_property('speed', 2)
    change_property('estimated-display-fps', 110)
    advance_video(2, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 1 and fixture_properties['video-sync'] == 'audio',
        'stale estimate outlived the actual divided target')
end)
check('a proven full-rate run still releases an insufficient divided target during 2x playback', function()
    local reduced = busy_window_after_smooth_playback()
    play_at_estimate(reduced, 2)
    fixture_properties['container-fps'] = 30
    change_property('speed', 2)
    advance_video(2, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 1 and fixture_properties['video-sync'] == 'audio',
        'waiting for a healthy recovery stalled the speed guard')
end)
check('missing estimate during a sustained speed increase still releases the known divided cap', function()
    start_reduced_video(170)
    change_property('speed', 2)
    change_property('estimated-display-fps', nil)
    advance_video(2, 2)
    require_true(fixture_properties['d3d11-sync-interval'] == 1 and fixture_properties['video-sync'] == 'audio',
        'absent estimate masked the known cap')
end)
check('a previously smooth window recovers full refresh after desktop load without cycling under sustained load', function()
    local reduced = busy_window_after_smooth_playback()
    play_at_estimate(reduced, 2)
    require_true(fixture_properties['display-fps-override'] == reduced, 'retried before the lower rate settled')
    play_at_estimate(reduced, 5)
    require_true(fixture_properties['display-fps-override'] == 170 and fixture_properties['d3d11-sync-interval'] == 1,
        'window stayed at one third refresh until the video was reopened')
    require_true(fixture_properties['video-sync'] == 'display-vdrop')
    change_property('display-fps', 170)
    require_true(math.abs(frame_interval - 1 / 170) < 0.000001 and overlay.data:find('滚动弹幕', 1, true),
        'the animation timer or scrolling overlay did not follow the recovered output')
    play_at_estimate(110, 2)
    change_property('display-fps', reduced)
    play_at_estimate(reduced, 16)
    require_true(fixture_properties['display-fps-override'] == reduced and fixture_properties['d3d11-sync-interval'] == 3,
        'persistently overloaded output kept retrying full refresh')
end)
check('the native display estimate catches up over multiple seconds after restoring full refresh', function()
    local reduced = busy_window_after_smooth_playback()
    play_at_estimate(reduced, 6)
    change_property('display-fps', 170)
    -- The libmpv estimate still contains the previous 56 Hz presents after switching back.
    for _, estimate in ipairs({58, 62, 72, 84, 104, 124, 146, 164}) do
        play_at_estimate(estimate, 1)
        require_true(fixture_properties['display-fps-override'] == 170 and fixture_properties['d3d11-sync-interval'] == 1
            and fixture_properties['video-sync'] == 'display-vdrop', 'stale samples immediately undid full refresh at ' .. estimate)
    end
    play_at_estimate(100, 2)
    require_true(fixture_properties['display-fps-override'] == reduced, 'real overload after recovery was ignored')
end)
check('a rising estimate that stalls or stays far below target does not defer overload forever', function()
    for _, stall in ipairs({true, false}) do
        local reduced = busy_window_after_smooth_playback()
        play_at_estimate(reduced, 6)
        change_property('display-fps', 170)
        for second = 1, stall and 5 or 13 do
            play_at_estimate(stall and math.min(65, 56 + 4 * second) or (56 + 4 * second), 1)
        end
        require_true(fixture_properties['display-fps-override'] == reduced, 'overload guard did not resume')
    end
end)
check('an improving estimate cannot hide a failed display clock during recovery', function()
    local reduced = busy_window_after_smooth_playback()
    play_at_estimate(reduced, 6)
    change_property('display-fps', 170)
    fixture_properties['display-sync-active'] = false
    play_at_estimate(65, 1)
    play_at_estimate(80, 1)
    require_true(fixture_properties['video-sync'] == 'audio', 'unhealthy playback kept the recovering display clock')
end)
check('rejected recovery keeps both reduced settings until the original clock can be restored', function()
    for _, name in ipairs({'display-fps-override', 'd3d11-sync-interval'}) do
        local reduced = busy_window_after_smooth_playback()
        fixture_properties['fixture-reject-' .. name] = true
        play_at_estimate(reduced, 7)
        require_true(fixture_properties['display-fps-override'] == reduced and fixture_properties['d3d11-sync-interval'] == 3,
            'partial recovery unpaired the display clock and present interval')
        fixture_properties['fixture-reject-' .. name] = nil
        call('momoka-danmaku-clear', tostring(serial), '2')
        require_true(fixture_properties['display-fps-override'] == 170 and fixture_properties['d3d11-sync-interval'] == 1)
    end
end)
check('rounded display readings allow a second recovery only after sustained full-rate playback', function()
    local reduced = busy_window_after_smooth_playback()
    for attempt = 1, 2 do
        change_property('display-fps', 56.666667)
        play_at_estimate(56, 6)
        require_true(fixture_properties['display-fps-override'] == 170, 'rounded display rate prevented recovery ' .. attempt)
        change_property('display-fps', 169.999999)
        play_at_estimate(164, 7)
        play_at_estimate(110, 2)
        require_true(fixture_properties['display-fps-override'] == reduced)
    end
end)
check('waiting for full refresh cannot charge paused time or replace changed output settings', function()
    local reduced = busy_window_after_smooth_playback()
    play_at_estimate(reduced, 2)
    change_property('pause', true)
    fixture_clock = fixture_clock + 30
    change_property('pause', false)
    require_true(fixture_properties['display-fps-override'] == reduced, 'paused time looked like sustained recovery')
    fixture_properties['display-fps-override'] = 144
    play_at_estimate(reduced, 8)
    require_true(fixture_properties['display-fps-override'] == 144 and fixture_properties['d3d11-sync-interval'] == 3,
        'recovery overwrote a newer output configuration')
end)
check('overloaded composition divides the present rate and restores both settings on clear', function()
    loaded_composition()
    render()
    local rate = fixture_properties['display-fps-override']
    require_true(rate >= 50 and rate <= 60 and math.abs(rate * fixture_properties['d3d11-sync-interval'] - 170) < 0.001,
        'repeating at 170 Hz still overloads the presentation queue')
    change_property('display-fps', rate)
    change_property('estimated-display-fps', rate)
    fixture_clock, fixture_properties['time-pos'] = 3, 3
    render()
    require_true(fixture_properties['video-sync'] == 'display-vdrop' and math.abs(frame_interval - 1 / rate) < 0.000001)
    call('momoka-danmaku-clear', tostring(serial), '2')
    require_true(fixture_properties['video-sync'] == 'audio' and fixture_properties['d3d11-sync-interval'] == 1
        and fixture_properties['display-fps-override'] == 170, 'temporary rate leaked past clear')
end)
check('rejected composition changes roll back and later timing choices stay in force', function()
    for _, name in ipairs({'display-fps-override', 'd3d11-sync-interval'}) do
        loaded_composition()
        fixture_properties['fixture-reject-' .. name] = true
        render()
        require_true(fixture_properties['display-fps-override'] == 170 and fixture_properties['d3d11-sync-interval'] == 1
            and fixture_properties['video-sync'] == 'audio', 'partial rate change leaked on rejection')
    end
    loaded_composition(); render()
    fixture_properties['display-fps-override'] = 144
    change_property('video-sync', 'display-resample')
    require_true(fixture_properties['display-fps-override'] == 144 and fixture_properties['d3d11-sync-interval'] == 1
        and fixture_properties['video-sync'] == 'display-resample', 'new timing choice overwritten')
end)
check('the old refresh estimate can outlive a rate change but stalled playback still releases it', function()
    loaded_composition(); render()
    change_property('display-fps', fixture_properties['display-fps-override'])
    change_property('estimated-display-fps', 90)
    fixture_clock, fixture_properties['time-pos'] = 2.2, 2.2
    render()
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'pre-change estimate rejected a working rate')
    fixture_clock = 3.4
    render()
    require_true(fixture_properties['video-sync'] == 'audio' and fixture_properties['display-fps-override'] == 170
        and fixture_properties['d3d11-sync-interval'] == 1, 'stall failed to restore original output')
end)
check('a file handoff releases the reduced present rate even when the next sync mode is already set', function()
    loaded_composition(); render()
    require_true(fixture_properties['d3d11-sync-interval'] > 1)
    fixture_properties['user-data/momoka-danmaku-cadence-blocked'] = true
    fixture_properties['video-sync'] = 'display-resample'
    fire('end-file'); fire('start-file')
    require_true(fixture_properties['video-sync'] == 'display-resample' and fixture_properties['d3d11-sync-interval'] == 1
        and fixture_properties['display-fps-override'] == 170, 'old rate carried into successor')
end)
check('scrolling keeps display repeats below nominal refresh while 25 fps playback advances normally', function()
    start_loaded_display()
    for frame = 1, 60 do
        fixture_clock = frame / 25
        fixture_properties['time-pos'] = fixture_clock
        render()
    end
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'healthy 110 Hz output fell back to 25 fps video')
    require_true(fixture_properties['user-data/momoka-danmaku-cadence-active'] == true)
    call('momoka-danmaku-clear', tostring(serial), '2')
    require_true(fixture_properties['video-sync'] == 'audio', 'clear did not restore the original clock')
end)
check('a high display estimate cannot mask slow media or an inactive display clock', function()
    for _, active in ipairs({true, false}) do
        start_loaded_display()
        fixture_properties['display-sync-active'] = active
        fixture_clock = 1.2
        fixture_properties['time-pos'] = active and 0.6 or 1.2
        render()
        require_true(fixture_properties['video-sync'] == 'audio', 'unusable display clock kept ownership')
    end
end)
check('cadence samples restart on speed changes, seek, pause and buffering', function()
    start_loaded_display()
    fixture_clock = 0.8
    fixture_properties['time-pos'] = 0.8
    change_property('speed', 2)
    fixture_clock = 1.2
    fixture_properties['time-pos'] = 1.6
    render()
    fixture_clock = 2.4
    fixture_properties['time-pos'] = 4
    render()
    fixture_properties['time-pos'] = 40
    fire('seek')
    for _, property in ipairs({'pause', 'paused-for-cache'}) do
        fixture_clock = fixture_clock + 0.6
        fixture_properties['time-pos'] = fixture_properties['time-pos'] + 1.2
        render()
        change_property(property, true)
        fixture_clock = fixture_clock + 3
        change_property(property, false)
    end
    require_true(fixture_properties['video-sync'] == 'display-vdrop', 'clock change counted as slow playback')
    fixture_clock = fixture_clock + 1.2
    fixture_properties['time-pos'] = fixture_properties['time-pos'] + 1.2
    render()
    require_true(fixture_properties['video-sync'] == 'audio', '1x progress mistaken for healthy 2x playback')
end)
check('a sustained mismatch between requested and measured display cadence releases temporary synchronization', function()
    restart(); fixture_properties['video-sync']='audio'
    fixture_properties['display-fps']=60
    load({comment(0,'异常显示节拍保护')})
    require_true(fixture_properties['video-sync']=='display-vdrop')
    change_property('estimated-display-fps',6)
    fixture_clock=0.4; render()
    require_true(fixture_properties['video-sync']=='display-vdrop', 'one transient sample disabled display cadence')
    fixture_clock=1.1; render()
    require_true(fixture_properties['video-sync']=='audio', 'bad Present timing left temporary display-sync slowing video')
    require_true(fixture_properties['user-data/momoka-danmaku-cadence-active']==false)
    change_property('estimated-display-fps',60)
    load({comment(0,'不反复切时序')},{show=true},2)
    require_true(fixture_properties['video-sync']=='audio', 'appearance reload repeatedly re-entered a rejected display clock')
end)
check('a brief display estimate mismatch recovers without leaving a stale timeout or suppressing later scrolling', function()
    restart(); fixture_properties['video-sync']='audio'; fixture_properties['display-fps']=60
    load({comment(0,'暂态显示节拍')})
    change_property('estimated-display-fps',6)
    fixture_clock=0.4; change_property('estimated-display-fps',59.94)
    fixture_clock=1.2; render()
    require_true(fixture_properties['video-sync']=='display-vdrop', 'transient low refresh sample permanently suppressed cadence')
    change_property('estimated-display-fps',6)
    fixture_clock=2.3; render()
    require_true(fixture_properties['video-sync']=='audio', 'later sustained mismatch was not rearmed')
    restart(); fixture_properties['video-sync']='audio'; fixture_properties['display-fps']=60
    fixture_properties['estimated-display-fps']=60
    load({comment(0,'后续正常显示')})
    require_true(fixture_properties['video-sync']=='display-vdrop', 'old display failure blocked a new file')
end)
local function with_dispatched_timer(action)
    -- mpv defaults.lua rearms periodic callbacks from their actual dispatch time.
    -- Model that boundary here, while observing native-style kill/resume rearming.
    local original_kill, original_resume = timer.kill, timer.resume
    local due = timer.enabled and fixture_clock + timer.timeout or nil
    timer.kill = function(self) due = nil; return original_kill(self) end
    timer.resume = function(self)
        local was_enabled = self.enabled
        local result = original_resume(self)
        if not was_enabled then due = fixture_clock + self.timeout end
        return result
    end
    local function dispatch(late)
        require_true(timer.enabled and due ~= nil, 'no enabled timer deadline to dispatch')
        fixture_clock = due + late
        fixture_properties['time-pos'] = math.floor(fixture_clock * 24 + 0.000001) / 24
        due = fixture_clock + timer.timeout
        local requests = #fixture_async_requests
        timer.callback()
        return fixture_clock, due, #fixture_async_requests - requests
    end
    local ok, failure = pcall(action, dispatch, function() return due end)
    timer.kill, timer.resume = original_kill, original_resume
    if not ok then error(failure) end
end
check('late animation callbacks keep the original display phase without accumulating timer drift', function()
    with_dispatched_timer(function(dispatch)
        restart(); load({comment(0, '迟到回调不累积漂移')}); change_property('display-fps', 60)
        local interval, origin, late = 1 / 60, fixture_clock, 0.0008
        for frame = 1, 120 do
            local actual, next_due, draws = dispatch(late)
            require_true(math.abs(actual - (origin + frame * interval + late)) < 0.00001,
                'periodic dispatch delay accumulated by frame ' .. frame .. ': phase='
                    .. tostring(actual - origin - frame * interval))
            require_true(draws == 1, 'one animation dispatch did not produce exactly one current frame')
            require_true(next_due > actual and math.abs(next_due - (origin + (frame + 1) * interval)) < 0.00001,
                'next animation deadline lost the original display phase')
        end
    end)
end)
check('a long animation callback delay skips expired frames and schedules one future frame', function()
    with_dispatched_timer(function(dispatch)
        restart(); load({comment(0, '长迟到只画最新帧')}); change_property('display-fps', 60)
        local interval, origin = 1 / 60, fixture_clock
        dispatch(0.0008)
        local actual, next_due, draws = dispatch(0.2508)
        require_true(draws == 1, 'late animation replayed expired frames instead of drawing only the latest one')
        require_true(next_due > actual and next_due - actual < interval,
            'late animation did not rejoin a future display deadline within one interval')
        local phase = (next_due - origin) / interval
        require_true(math.abs(phase - math.floor(phase + 0.5)) < 0.00001,
            'long callback delay shifted all future display deadlines')
        local after, following, next_draws = dispatch(0.0008)
        require_true(next_draws == 1 and after - actual > interval * 0.8
            and following > after and following - after < interval,
            'recovery emitted a catch-up burst or stopped future animation')
    end)
end)
check('pause and display-rate changes restart animation cadence from their own resume time', function()
    with_dispatched_timer(function(dispatch, deadline)
        restart(); load({comment(0, '恢复与刷新率重锚节拍')}); change_property('display-fps', 60)
        dispatch(0.0008)
        change_property('pause', true)
        require_true(not timer.enabled and deadline() == nil, 'pause retained a scheduled animation deadline')
        fixture_clock = fixture_clock + 1
        change_property('pause', false)
        local resumed = fixture_clock
        require_true(math.abs(deadline() - resumed - 1 / 60) < 0.00001, 'resume retained an expired deadline')
        dispatch(0.0008)
        change_property('display-fps', 120)
        local changed = fixture_clock
        require_true(math.abs(deadline() - changed - 1 / 120) < 0.00001, 'refresh change retained the old display cadence')
        for frame = 1, 12 do
            local actual = dispatch(0.0008)
            require_true(math.abs(actual - changed - frame / 120 - 0.0008) < 0.00001,
                'resumed refresh cadence accumulated timer delay')
        end
    end)
end)
fixture_native_command('script-message', 'fixture-result', utils.format_json(checks))
