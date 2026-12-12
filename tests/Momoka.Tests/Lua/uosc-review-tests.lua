-- Executed only by lua51.dll. All mp values and events are deterministic local fixtures.
package.path = fixture_root .. '/assets/mpv-ui/scripts/uosc/?.lua;' .. package.path
os = nil
debug = nil
-- Menu.lua 装载时会用 io.open 探 Segoe Fluent Icons / Segoe MDL2 Assets 两个字型文件（MOMOKA[menu-icon]）。
-- 这里给一个「永远打不开」的 io.open：离线夹具照旧不碰磁盘，那条探针走它自己的「找不到就退回
-- MaterialIconsRound」分支。直接把 io 置 nil 会让 Menu.lua 在 require 阶段就炸掉，整套夹具一条都跑不到。
io = {open = function() return nil end}
local function noop() end
local events, observers, commands, results, timeouts = {}, {}, {}, {}, {}
local function timer(callback)
    return {timeout = 0, callback = callback, kill = noop, resume = noop, stop = noop, is_enabled = function() return false end}
end
mp = {
    get_time = function() return 10 end,
    get_property = function(_, fallback) return fallback or '1000' end,
    get_property_native = function(_, fallback) return fallback end,
    add_timeout = function(delay, callback) local value = timer(callback); value.delay = delay; timeouts[#timeouts + 1] = value; return value end,
    add_periodic_timer = function(_, callback) return timer(callback) end,
    observe_property = function(name, kind, callback) observers[name] = observers[name] or {}; table.insert(observers[name], callback) end,
    unobserve_property = noop,
    register_event = function(name, callback) events[name] = events[name] or {}; table.insert(events[name], callback) end,
    unregister_event = noop,
    register_script_message = noop,
    get_script_name = function() return 'uosc' end,
    set_key_bindings = noop, add_key_binding = noop, add_forced_key_binding = noop,
    remove_key_binding = noop, enable_key_bindings = noop, disable_key_bindings = noop,
    get_property_bool = function(_, fallback) return fallback or false end,
    set_property = noop, set_property_bool = noop,
    set_property_native = function(name, value) table.insert(commands, {name, value}); state[name] = value end,
    commandv = function(...) table.insert(commands, {...}) end,
    command = function(command) table.insert(commands, {'command', command}) end,
}
msg = {error = function(message) error(message) end, warn = noop}
utils = {}
assdraw = {ass_new = function() return setmetatable({text = '', scale = 1}, {__index = function() return noop end}) end}
-- 真机上文字宽度由 main.lua 注入的 text_width 提供（lib/text 用 mp 的 OSD 量，属于系统边界）。离线夹具
-- 给一个按字符数估的确定性实现：R12 问的是「光标跟不跟着文字走、空框时是不是贴左」，不量像素级字宽。
text_width = function(value, opts)
    local size = (opts and opts.size) or 17
    local length = 0
    for _ in tostring(value):gmatch('[%z\1-\127\194-\244][\128-\191]*') do length = length + 1 end
    return length * size * 0.5
end
QUARTER_PI_SIN = math.sin(math.pi / 4)
fg, bg, fgt, bgt = 'FFFFFF', '000000', '000000', 'FFFFFF'
options = {flash_duration = 1000, animation_duration = 100, proximity_in = 40, proximity_out = 120, autohide = false,
    volume = 'right', volume_size = 40, volume_border = 1, volume_step = 1, font_scale = 1,
    speed_step_is_factor = false, speed_step = 0.1, controls = '<video,audio>speed',
    controls_size = 32, controls_spacing = 2, controls_margin = 8}
state = {platform = 'fixture', render_delay = 1/60, render_last_time = 0, scale = 1, radius = 2,
    is_idle = false, is_video = true, has_audio = true, volume = 50, volume_max = 130, speed = 1}
config = {refine = {}, cursor_leave_fadeout_elements = {}, opacity = {controls = 0, slider = 1, slider_gauge = 1}}
display = {width = 1280, height = 720}
request_render = noop
require('lib/std')
Elements = require('elements/Elements')
cursor = require('lib/cursor')
require('lib/utils')
request_render = noop
Menu = require('elements/Menu')
require('elements/Curtain'):new()
momoka_click_pause_cancel = noop

local function test(name, action)
    local ok, message = pcall(action)
    results[#results + 1] = (ok and 'PASS ' or 'FAIL ') .. name .. (ok and '' or ': ' .. tostring(message))
    if not ok then fixture_failures = fixture_failures + 1 end
end
fixture_failures = 0
for _, text in ipairs({'中文', '😀文', 'a文'}) do
    test('R10 forward delete removes one complete UTF-8 character: ' .. text, function()
        local menu = setmetatable({current = {id='fixture', search_style='on_demand', items={}, search={query=text,cursor=0}},
            type_to_search=false, search_trigger=noop}, {__index=Menu})
        menu:handle_shortcut(create_shortcut('del'), {event='down',is_mouse=false})
        assert(menu.current.search.query == '文', 'invalid forward deletion')
    end)
end
local volume = require('elements/Volume'):new()
volume.slider.enabled = true
volume.slider:set_coordinates(1200, 100, 1240, 400)
volume.min_visibility = 1
cursor.first_real_mouse_move_received, cursor.hidden = true, false
cursor.x, cursor.y = 1220, 250
volume.slider:render()
test('R11 cursor.leave releases volume drag without any volume write', function()
    cursor:trigger('primary_down', create_shortcut('primary_down'))
    assert(volume.slider.pressed, 'real primary down did not begin drag')
    commands = {}
    cursor:leave()
    assert(not volume.slider.pressed, 'drag remains active')
    assert(#commands == 0, 'leave emitted volume write')
end)
for _, value in ipairs({math.huge, -math.huge, 0/0}) do
    test('R11 invalid cursor coordinate emits no volume command', function()
        volume.slider.pressed = true
        cursor.y = value
        commands = {}
        volume.slider:on_global_mouse_move()
        assert(not volume.slider.pressed and #commands == 0, 'invalid coordinate was applied')
    end)
end
test('R11 valid drag still applies volume', function()
    volume.slider.pressed = true
    cursor.y = 250
    commands = {}
    volume.slider:on_global_mouse_move()
    assert(#commands == 1 and commands[1][1] == 'no-osd' and commands[1][3] == 'volume')
end)

-- R12 MOMOKA[danmaku-editor] — 弹幕面板的日期/数字编辑条（`search_align = 'left'`）空输入时，光标必须和
-- 占位符同一个起点。2026-12-12 用户报「这个光标要显示在左侧」，截图为「首播年」空框 + 右沿那条白竖线：
-- 占位符已经贴左，光标却还按右对齐的默认值 rect.bx + 1 画在框的另一头。这里直接驱动生产代码的 Menu
-- 绘制路径（draw_panel），只把 ass 换成记录器，断言光标起点等于占位符起点 —— 老代码会把光标画到框右沿。
local function geometry_options()
    -- 真实运行时这些键来自 main.lua 的选项表；离线夹具只补菜单几何真正读过的那一批，缺一个就是 nil 算术。
    for key, value in pairs({
        menu_scale = 1, menu_font_size = 17, menu_hint_font_size = 16, menu_item_height = 36,
        menu_min_width = 260, menu_padding = 4, menu_separator_gap = 4, menu_item_indent = 0,
        menu_item_pad_right = 10, menu_item_padding = 8, menu_hint_color = 'FFFFFF',
        menu_background_color = '000000', menu_outline_color = 'FFFFFF', menu_hover_inset = 1,
        menu_hover_radius = 4, menu_separator_color = 'FFFFFF', menu_text_color = 'FFFFFF',
        menu_active_color = 'FFFFFF', menu_active_back_color = '000000',
        menu_focused_color = 'FFFFFF', menu_focused_back_color = '000000',
        menu_outline_size = 1, menu_corner_radius = 4, menu_panel_gap = 2, menu_type_to_search = true,
        font_scale = 1, font_bold = true, border_radius = 4,
    }) do options[key] = options[key] or value end
end

local function draw_editor(query, align)
    geometry_options()
    local menu = {
        is_root = false, title = nil, ass_safe_title = '首播年',
        search = {query = query, cursor = #query, min_top = 0, max_width = 0, source = {top = 0}},
        search_style = 'palette', search_debounce = 'submit',
        search_icon = false, search_align = align, search_suggestion = '',
        max_width = 200, id = 'fixture',
        items = {}, item_tops = {}, scroll_y = 0, height = 40, scroll_height = 0,
    }
    local instance = setmetatable({all = {menu}, current = menu, root = menu, by_id = {fixture = menu},
        type = 'menu', opacity = 1, layout = nil, mouse_nav = false}, {__index = Menu})
    instance:update_content_dimensions()
    local text_calls, rect_calls = {}, {}
    local ass = {
        rect = function(_, ax, ay, bx, by, opts)
            rect_calls[#rect_calls + 1] = {ax = ax, ay = ay, bx = bx, by = by, opts = opts}
        end,
        txt = function(_, x, y, anchor, value, opts)
            text_calls[#text_calls + 1] = {x = x, y = y, anchor = anchor, text = value, opts = opts}
        end,
        icon = noop, texture = noop,
    }
    instance:draw_panel(ass, {menu = menu, x = 0, y = 0, w = 260, h = 120})
    return text_calls, rect_calls, instance
end

test('R12 empty danmaku editor puts the caret at the left, on the placeholder', function()
    local text_calls, rect_calls, instance = draw_editor('', 'left')
    local placeholder
    for _, call in ipairs(text_calls) do
        if call.text == '首播年' then placeholder = call end
    end
    assert(placeholder, '左对齐的编辑条没有画出占位符')
    local caret = rect_calls[#rect_calls]
    assert(caret, '没有画出光标')
    assert(caret.ax == placeholder.x,
        '光标没贴左：caret.x=' .. tostring(caret.ax) .. '，占位符.x=' .. tostring(placeholder.x))
    assert(caret.ax < 260 / 2, '光标仍偏右：caret.x=' .. tostring(caret.ax))
end)

test('R12 typed danmaku editor keeps the caret right after the text', function()
    -- 空框那一刻的占位符起点，拿它当「贴左的起点」参照，不写死像素、也不依赖空框那一条的光标对不对。
    local empty_texts = draw_editor('', 'left')
    local origin
    for _, call in ipairs(empty_texts) do
        if call.text == '首播年' then origin = call.x end
    end
    assert(origin, '左对齐的编辑条没有画出占位符')

    local text_calls, rect_calls = draw_editor('2024', 'left')
    local head
    for _, call in ipairs(text_calls) do
        if call.text:find('2024', 1, true) then head = call end
    end
    assert(head, '左对齐的编辑条没有把输入内容画出来')
    local caret = rect_calls[#rect_calls]
    -- head 按 an=6（右端对齐）画在断点上，tail 按 an=4（左端对齐）从同一点续下去：光标就落在这个断点。
    assert(caret.ax == head.x,
        '光标没落在文字断点上：caret.x=' .. tostring(caret.ax) .. '，断点.x=' .. tostring(head.x))
    assert(caret.ax > origin, '打了字光标却没跟着往右走：caret.x=' .. tostring(caret.ax))
    assert(caret.ax < 260, '光标跑出输入框：caret.x=' .. tostring(caret.ax))
end)

test('R12 right aligned search keeps its caret at the right edge', function()
    local _, rect_calls = draw_editor('', 'right')
    local caret = rect_calls[#rect_calls]
    assert(caret and caret.ax > 260 / 2, '右对齐的搜索框光标不该被挪到左边：caret.x=' .. tostring(caret and caret.ax))
end)

fixture_result = table.concat(results, '\n')
