do
	local native_mp = {}
	for key, value in pairs(mp) do native_mp[key] = value end
	local results = {}
	local clock, timers, commands, properties, keys, observers
	local original_request_render, original_tween = request_render, tween
	local original_primary_up = {}
	for _, callback in ipairs(cursor.handlers.primary_up) do original_primary_up[#original_primary_up + 1] = callback end
	local function require_equal(actual, expected, message)
		if actual ~= expected then error((message or 'mismatch') .. ': ' .. tostring(actual) .. ' ~= ' .. tostring(expected)) end
	end
	local function emit(name)
		for _, callback in ipairs(fixture_events[name] or {}) do callback({event = name}) end
	end
	local function advance(seconds)
		clock = clock + seconds
		for _ = 1, 10 do
			local due = false
			for _, timer in ipairs(timers) do
				if timer.enabled and timer.at <= clock then
					timer.enabled, due = false, true
					timer.callback()
				end
			end
			if not due then return end
		end
	end
	local function count_command(first, second)
		local count = 0
		for _, command in ipairs(commands) do
			if command[1] == first and (second == nil or command[2] == second) then count = count + 1 end
		end
		return count
	end
	local function canvas()
		cursor:clear_zones()
		momoka_click_pause_zone()
		cursor.x, cursor.y, cursor.hidden, cursor.disabled = 400, 350, false, false
	end
	local function down() cursor:trigger('primary_down', create_shortcut('primary_down')) end
	local function up() cursor:trigger('primary_up', create_shortcut('primary_up')) end
	local function cancel_up() cursor:create_primary_handler()({event = 'up', canceled = true}) end
	local function menu(data)
		local value
		local item = Menu:open(data or {type = 'fixture', items = {{title = 'one', value = 1}, {title = 'two', value = 2}, {title = 'three', value = 3}}},
			function(event) if event.type == 'activate' then value = event.value end end)
		return item, function() return value end
	end
	local function reset()
		if Menu:is_open() then Menu:close(true) end
		clock, timers, commands, properties, keys, observers = 100, {}, {}, {}, {}, {}
		display.width, display.height, display.bx, display.by, display.initialized = 1280, 720, 1280, 720, true
		state.scale, state.fullormaxed, state.pause, state.duration, state.time, state.is_video = 1, false, false, 1000, 100, true
		state.ime_active = false
		state.is_movie = false
		if Elements.top_bar then Elements.top_bar:reset_network_file(); Elements.top_bar.group_title = nil end
		options.show_file_info, options.show_network_speed = true, true
		cursor.last_events = {}
		cursor.handlers.primary_up = {}
		for _, callback in ipairs(original_primary_up) do cursor.handlers.primary_up[#cursor.handlers.primary_up + 1] = callback end
		cursor.history:clear()
		cursor.first_real_mouse_move_received = true
		cursor.x, cursor.y, cursor.hidden, cursor.disabled = 400, 350, false, false
		Elements.curtain.dependents, Elements.curtain.opacity = {}, 0
		momoka_click_pause_pending, momoka_click_pause_press_last = nil, nil
		momoka_click_pause_second_half, momoka_click_pause_focus_at = false, nil
		if momoka_click_pause_reset then momoka_click_pause_reset() end
		canvas()
	end
	local function test(name, run)
		local ok, detail = pcall(function() reset(); run() end)
		results[#results + 1] = {name = name, passed = ok, detail = ok and '' or tostring(detail)}
	end
	native_mp.add_timeout(0.2, function()
		local ok, fatal = pcall(function()
			mp.get_time = function() return clock end
			mp.add_timeout = function(delay, callback)
				local timer = {timeout = delay, at = clock + delay, callback = callback, enabled = true}
				function timer:kill() self.enabled = false end
				function timer:resume() self.at, self.enabled = clock + self.timeout, true end
				function timer:is_enabled() return self.enabled end
				timers[#timers + 1] = timer
				return timer
			end
			mp.commandv = function(...) commands[#commands + 1] = {...}; return true end
			mp.command = function(value) commands[#commands + 1] = {'command', value}; return true end
			mp.set_property_native = function(name, value) properties[name] = value; return true end
			mp.set_property_bool = mp.set_property_native
			mp.set_property = mp.set_property_native
			mp.get_property_native = function(name, fallback)
				if properties[name] ~= nil then return properties[name] end
				if name == 'input-doubleclick-time' then return 300 end
				if name == 'input-bindings' then return {{key = 'SPACE'}, {key = 'F8'}, {key = 'Ctrl+i'}} end
				return native_mp.get_property_native(name, fallback)
			end
			mp.get_property_bool = function(name, fallback)
				if properties[name] ~= nil then return properties[name] end
				return fallback or false
			end
			mp.add_forced_key_binding = function(key, name, callback, flags) keys[key] = {name = name, callback = callback, flags = flags or {}} end
			mp.remove_key_binding = function(name)
				for key, binding in pairs(keys) do if binding.name == name then keys[key] = nil end end
			end
			mp.observe_property = function(name, _, callback) observers[name] = callback; callback(name, mp.get_property_native(name)) end
			mp.unobserve_property = function() end
			request_render = function() end
			tween = function(_, to, setter, duration_or_callback, callback)
				setter(type(to) == 'function' and to() or to)
				local done = type(duration_or_callback) == 'function' and duration_or_callback or callback
				if done then done() end
				return nil
			end
			clock, timers, commands, properties, keys = 100, {}, {}, {}, {}
			test('menu close does not click through to underlying button', function()
				local button = {ax = 350, ay = 300, bx = 450, by = 400}
				local clicked = 0
				cursor:zone('primary_click', button, function() clicked = clicked + 1 end)
				cursor:zone('primary_down', display, function() end)
				down()
				cursor:clear_zones()
				cursor:zone('primary_click', button, function() clicked = clicked + 1 end)
				advance(0.2); up()
				require_equal(clicked, 0)
			end)
			test('a release cannot activate a newly revealed button', function()
				local clicked = 0
				down()
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400}, function() clicked = clicked + 1 end)
				advance(0.05); up()
				require_equal(clicked, 0)
			end)
			test('secondary compound clicks keep the secondary event identity', function()
				local event
				cursor:zone('secondary_click', {ax = 350, ay = 300, bx = 450, by = 400}, function(shortcut) event = shortcut.key end)
				cursor:trigger('secondary_down', create_shortcut('secondary_down'))
				cursor:trigger('secondary_up', create_shortcut('secondary_up'))
				require_equal(event, 'secondary_click')
			end)
			test('button capture survives a render with a new rectangle', function()
				local owner, clicked = {}, 0
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400, input_owner = owner}, function() clicked = clicked + 1 end)
				down(); cursor:clear_zones()
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400, input_owner = owner}, function() clicked = clicked + 1 end)
				up(); require_equal(clicked, 1)
			end)
			test('normal compound button click fires exactly once', function()
				local clicked = 0
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400}, function() clicked = clicked + 1 end)
				down(); advance(0.05); up()
				require_equal(clicked, 1)
			end)
			test('centered to anchored menu replacement releases curtain', function()
				menu()
				require_equal(#Elements.curtain.dependents, 1)
				local replacement = menu({type = 'picture', momoka_anchor = true, items = {{title = 'one', value = 1}}})
				replacement:close(true)
				require_equal(#Elements.curtain.dependents, 0)
				require_equal(Elements.curtain.opacity, 0)
			end)
			test('centered menu replacement owns one curtain registration', function()
				menu(); menu(); menu()
				require_equal(#Elements.curtain.dependents, 1)
				Menu:close(true)
				require_equal(#Elements.curtain.dependents, 0)
			end)
			-- 2026-11-29 晚用户令「参考 uosc 加上标题」：有 title 的根菜单按 uosc 5.12 的
			-- item_height 36 / padding 4 留一行标题（scroll_step + 分隔 + 1），无 title 的画面菜单不占行。
			test('titled root menus reserve a title row like upstream uosc', function()
				local titled = menu({type = 'episodes', title = 'Episodes', items = {{title = 'one', value = 1}}})
				local title_h = titled:title_row_height(titled.root)
				assert(title_h > 0, 'titled menu should reserve a title row')
				local res = titled:render()
				assert(res.text:find('Episodes', 1, true), 'root title should be drawn in the header')
				require_equal(titled.layout[1].h, 36 + title_h + 8)
				titled:close(true)
				local plain = menu({type = 'picture', items = {{title = 'one', value = 1, plain = true}}})
				require_equal(plain:title_row_height(plain.root), 0)
				plain:render()
				require_equal(plain.layout[1].h, 33 + 4)
				plain:close(true)
			end)

			-- 2026-11-29 用户令「把版本和选集的菜单改成和字幕、音频一样的显示方式」：选集/版本走
			-- uosc 自家字幕/音频菜单同一条路（屏幕居中＋幕布），宿主即便带了 momoka_anchor 也不据它
			-- 贴光标；只有右键/菜单键呼出的画面菜单仍在光标处弹出、不登记幕布。
			test('episode and version menus center like track pickers even when anchored', function()
				local episodes = menu({type = 'episodes', momoka_anchor = true, items = {{title = 'one', value = 1}}})
				require_equal(#Elements.curtain.dependents, 1)
				require_equal(episodes.anchor, nil)
				episodes:close(true)
				require_equal(#Elements.curtain.dependents, 0)
				local versions = menu({type = 'versions', momoka_anchor = true, items = {{title = 'one', value = 1}}})
				require_equal(#Elements.curtain.dependents, 1)
				require_equal(versions.anchor, nil)
				versions:close(true)
				require_equal(#Elements.curtain.dependents, 0)
				local picture = menu({type = 'picture', momoka_anchor = true, items = {{title = 'one', value = 1}}})
				require_equal(#Elements.curtain.dependents, 0)
				assert(picture.anchor ~= nil, 'picture menu should stay at the cursor')
				picture:close(true)
			end)
			test('menu keypad enter activates selected item', function()
				local item, picked = menu()
				item:select_index(2)
				item:handle_shortcut(create_shortcut('kp_enter'), {event = 'press', is_mouse = false})
				require_equal(picked(), 2)
			end)
			-- 2026-11-29 晚用户令「复刻 https://github.com/tomasklaen/uosc 弹窗的大小」：
			-- 回到 uosc 5.12 默认 —— 行高 36、内容最小宽 260、padding 4、正文 17（36×0.48）、右列 16；
			-- 缩放跟 uosc 的 state.scale（全屏/最大化乘 1.3，仍乘 DPI），不再只乘 hidpi。
			test('titled menus follow uosc 5.12 geometry and fullscreen scale', function()
				local item = menu()
				require_equal(item.font_size, 17)
				require_equal(item.item_height, 36)
				require_equal(item.min_width, 260)
				require_equal(item.font_size_hint, 16)
				assert(item.font_size_hint >= 10, 'picture hints became unreadable')
				item:close(true)
				local titled = menu({type = 'episodes', title = 'Episodes', items = {{title = 'one', value = 1}}})
				require_equal(titled.font_size, 17)
				require_equal(titled.item_height, 36)
				require_equal(titled.min_width, 260)
				titled:close(true)
			end)
			-- 2026-11-29 晚用户令「独占模式的右键菜单不行，要求做的跟集成模式一样 间距、字体大小啥的」：
			-- 画面菜单按集成 PictureMenu 的运行时实测 —— 正文 \fs16＋0.1px 同色描边、子菜单/开关行 30、
			-- 纯动作行 33、横向 padding 0＋纵向 2（加 1px 边框成 3）、外框 211×264，只跟 DPI，不随全屏/最大化 1.3 放大；
			-- 其余带标题菜单仍按 uosc 5.12。
			test('picture menu follows integrated flyout geometry and ignores fullscreen scale', function()
				local item = menu({type = 'picture', items = {
					{title = 'Play', items = {{title = 'child', value = 1}}},
					{title = 'Info…', value = 2, plain = true},
				}})
				require_equal(item.font_size, 16)
				require_equal(item.font_size_hint, 14)
				require_equal(item.item_height, 30)
				require_equal(item.item_plain_height, 33)
				require_equal(item.padding_x, 0)
				require_equal(item.padding_y, 2)
				require_equal(item:row_body_height(item.root.items[1]), 30)
				require_equal(item:row_body_height(item.root.items[2]), 33)
				require_equal(item.min_width, 94)
				state.fullscreen = true
				update_fullormaxed()
				require_equal(state.scale, 1.3)
				require_equal(item.font_size, 16)
				require_equal(item.item_height, 30)
				item:close(true)
			end)
			test('menu rows keep text legible with space for a check and hints', function()
				local item = menu()
				assert(item.item_height >= item.font_size + 12, 'rows crowd the text')
				assert(item.font_size_hint >= 11 and item.font_size_hint < item.font_size, 'hint hierarchy lost')
				assert(item.root.width >= 260, 'short labels collapse the uosc hit target')
				assert(item.item_indent > item.font_size + item.hover_inset, 'check overlaps the title')
				item:close(true)
			end)
			test('a separator after an action keeps its text and clickable row', function()
				local item, picked = menu({items = {
					{title = 'Playback information', value = 1, separator = true},
					{title = 'Settings', value = 2},
				}})
				assert(item:render().text:find('Playback information', 1, true), 'separator erased its action')
				local panel = item.layout[1]
				cursor.x, cursor.y = panel.x + 40, panel.y + item.padding + item.item_height / 2
				item:update_proximity()
				item:handle_cursor_down(); item:handle_cursor_up()
				require_equal(picked(), 1)
			end)
			test('a separator gap cannot activate its preceding action', function()
				local item, picked = menu({items = {
					{title = 'Action', value = 1, separator = true},
					{title = 'Next action', value = 2},
				}})
				item:select_index(1); item:render()
				local panel = item.layout[1]
				cursor.x, cursor.y = panel.x + 40, panel.y + item.padding + item.item_height + item.padding
				item:update_proximity()
				item:handle_cursor_down(); item:handle_cursor_up()
				require_equal(picked(), nil)
			end)
			test('a separated submenu remains visible and opens with the keyboard', function()
				local item = menu({items = {
					{title = 'Shaders', separator = true, items = {{title = 'Automatic', value = 1}}},
					{title = 'Settings', value = 2},
				}})
				assert(item:render().text:find('Shaders', 1, true), 'separator erased its submenu')
				item:select_index(1)
				item:handle_shortcut(create_shortcut('right'), {event = 'press', is_mouse = false})
				require_equal(item.current.title, 'Shaders')
			end)
			test('menus follow uosc fullscreen and maximized scale', function()
				-- 2026-11-29 晚「复刻 uosc 弹窗的大小」：uosc 菜单乘 state.scale，全屏/最大化 ×1.3。
				local item = menu()
				state.fullscreen = true
				update_fullormaxed()
				require_equal(state.scale, 1.3)
				require_equal(item.font_size, 22)
				require_equal(item.item_height, 47)
				state.fullscreen, state.maximized = false, true
				update_fullormaxed()
				require_equal(state.scale, 1.3)
				require_equal(item.font_size, 22)
				require_equal(item.item_height, 47)
				state.fullscreen, state.maximized = false, false
				update_fullormaxed()
				require_equal(state.scale, 1)
				require_equal(item.font_size, 17)
				require_equal(item.item_height, 36)
				item:close(true)
			end)
			test('menu font follows uosc hidpi scale', function()
				local item = menu()
				state.hidpi_scale = 1.5
				update_display_dimensions() -- state.scale 重算不依赖 osd 画布，harness 里 vo=null 也一样
				item:on_display()
				require_equal(item.font_size, 26)
				state.hidpi_scale = 1
				update_display_dimensions()
				item:on_display()
				require_equal(item.font_size, 17)
				item:close(true)
			end)
			test('picture menu follows the hidpi scale like the integrated flyout', function()
				local item = menu({type = 'picture', items = {{title = 'Play', value = 1}}})
				state.hidpi_scale = 1.5
				update_display_dimensions()
				item:on_display()
				require_equal(item.font_size, 24)
				require_equal(item.item_height, 45)
				require_equal(item.item_plain_height, 50)
				require_equal(item.min_width, 141)
				require_equal(item.padding_x, 0)
				require_equal(item.padding_y, 3)
				state.hidpi_scale = 1
				update_display_dimensions()
				item:on_display()
				require_equal(item.font_size, 16)
				require_equal(item.item_height, 30)
				item:close(true)
			end)
			test('menu pointer click supersedes keyboard selected row', function()
				local item, picked = menu()
				cursor.x, cursor.y = item.ax + item.padding + 10, item.current.top + item.scroll_step * 1.5
				item:update_proximity()
				item.mouse_nav = false
				item:select_index(3)
				item:handle_cursor_down()
				item:handle_cursor_up(create_shortcut('primary_up'))
				require_equal(picked(), 2)
			end)
			test('menu drag cancels on pointer leaving without infinite scroll', function()
				local rows = {}; for i = 1, 100 do rows[i] = {title = tostring(i), value = i} end
				local item = menu({type = 'fixture', items = rows})
				item:set_scroll_to(500)
				cursor.x, cursor.y = item.ax + 40, item.current.top + 40
				item:update_proximity(); item:handle_cursor_down()
				cursor:leave()
				require_equal(item.drag_last_y, nil)
				require_equal(item.is_dragging, false)
				require_equal(item.current.scroll_y, 500)
			end)
			test('timeline omits buffered seconds while retaining clocks and cache shading', function()
				local item = Elements.timeline
				local names = {'time', 'speed', 'cache_duration', 'time_human', 'destination_time_human', 'uncached_ranges',
					'chapter_ranges', 'chapters', 'ab_loop_a', 'ab_loop_b'}
				local saved = {}; for _, name in ipairs(names) do saved[name] = state[name] end
				local forced, proximity = item.forced_visibility, item.proximity_raw
				local ok, err = pcall(function()
					item.forced_visibility, item.proximity_raw = 1, 1
					state.time_human, state.destination_time_human = '01:40', '15:00'
					state.chapter_ranges, state.chapters, state.ab_loop_a, state.ab_loop_b = {}, {}, nil, nil
					state.uncached_ranges = {{0, 90}, {130, 1000}}
					item:update_dimensions()
					for _, sample in ipairs({{time = 100, cache = 30, speed = 1},
						{time = 500, cache = 10, speed = 2}, {time = 980, cache = 1, speed = 0.5}}) do
						state.time, state.cache_duration, state.speed = sample.time, sample.cache, sample.speed
						local rendered = item:render()
						assert(rendered and rendered.text:find('01:40', 1, true), 'elapsed time is missing')
						assert(rendered.text:find('15:00', 1, true), 'destination time is missing')
						assert(rendered.text:find('uosc_textures', 1, true), 'cache shading is missing')
						assert(not rendered.text:find(round(sample.cache / sample.speed) .. 's', 1, true),
							'buffered seconds still follow the timeline')
					end
				end)
				for _, name in ipairs(names) do state[name] = saved[name] end
				item.forced_visibility, item.proximity_raw = forced, proximity
				assert(ok, err)
			end)
			test('chapter ranges skip an opening longer than ten minutes', function()
				local function ranges(chapters)
					local _, value = serialize_chapter_ranges(chapters)
					return value
				end
				-- 2026-12-13 用户令「片头时长大于10分钟时不标为蓝色」：整片章节都叫「片头」的文件
				-- （牧神记 S01E113：0 与 16:01 两章同名）会逐段套色，时间轴从头蓝到尾。
				require_equal(#ranges({{time = 0, lowercase_title = '片头'}, {time = 961, lowercase_title = '片头'}}), 0)
				require_equal(#ranges({{time = 0, lowercase_title = '片头'}, {time = 601, lowercase_title = '正片'}}), 0)
				require_equal(#ranges({{time = 0, lowercase_title = '片头'}, {time = 600.5, lowercase_title = '正片'}}), 0)
				-- 恰好十分钟仍算片头：门槛是「大于」。
				local kept = ranges({{time = 0, lowercase_title = '片头'}, {time = 600, lowercase_title = '正片'}})
				require_equal(#kept, 1)
				require_equal(kept[1].start, 0)
				require_equal(kept[1]['end'], 600)
				-- 片尾没有这条上限。
				local ending = ranges({{time = 0, lowercase_title = '片尾'}})
				require_equal(#ending, 1)
				require_equal(ending[1]['end'], math.huge)
			end)
			test('uosc option reload cannot restore buffered seconds', function()
				local saved = options.buffered_time_threshold
				local ok, err = pcall(function()
					options.buffered_time_threshold = 60
					handle_options({buffered_time_threshold = true})
					require_equal(options.buffered_time_threshold, 0)
				end)
				options.buffered_time_threshold = saved
				assert(ok, err)
			end)
			test('timeline cancellation restores the original pause state', function()
				local item = Elements.timeline
				item:update_dimensions(); item:handle_cursor_down()
				require_equal(properties.pause, true)
				item:on_global_mouse_leave(); item:handle_cursor_up()
				require_equal(properties.pause, false)
			end)
			test('timeline release finishes fast dragging with an exact seek', function()
				local item = Elements.timeline
				item:update_dimensions(); item:handle_cursor_down(); item:set_from_cursor(true)
				cursor.x = 700
				item:handle_cursor_up()
				local last
				for _, command in ipairs(commands) do if command[1] == 'seek' then last = command end end
				require_equal(last[3], 'absolute+exact')
				require_equal(properties.pause, false)
			end)
			local function point_at(item)
				cursor.x, cursor.y = (item.ax + item.bx) / 2, (item.ay + item.by) / 2
				Elements:update_proximities()
				return assert(item:render()).text
			end
			local function speed_bar(value)
				properties.speed = value
				fixture_observers.speed('speed', value)
				Elements.timeline:update_dimensions()
				Elements.controls:reflow()
				local item = Elements.speed
				point_at(item)
				return item
			end
			local function wheel(event) cursor:trigger(event, create_shortcut(event)) end
			test('speed ruler uses the timeline background even after an opacity change', function()
				local item = speed_bar(1.25)
				local opacity = config.opacity.timeline
				local function background(drawing)
					return assert(drawing:match('\\1c&H(%x+)')) .. assert(drawing:match('\\alpha&H(%x+)&'))
				end
				for _, value in ipairs({opacity, 0.37}) do
					config.opacity.timeline = value
					local timeline, ruler = Elements.timeline:render().text, item:render().text
					config.opacity.timeline = opacity
					require_equal(background(ruler), background(timeline))
					assert(ruler:find('1.25x', 1, true), 'incorrect speed label')
				end
			end)
			test('speed wheel accumulates fast input and clamps both limits', function()
				speed_bar(1.25)
				wheel('wheel_up'); wheel('wheel_up')
				require_equal(properties.speed, 1.45, 'two ticks before the observer fires')
				wheel('wheel_down'); require_equal(properties.speed, 1.35)
				speed_bar(19.95); wheel('wheel_up'); require_equal(properties.speed, 20)
				speed_bar(0.1); wheel('wheel_down'); require_equal(properties.speed, 0.1)
			end)
			test('speed wheel preserves custom linear and factor steps', function()
				speed_bar(1.25)
				local step, factor = options.speed_step, options.speed_step_is_factor
				options.speed_step = 0.25
				wheel('wheel_up')
				local linear = properties.speed
				options.speed_step, options.speed_step_is_factor = 1.5, true
				wheel('wheel_up')
				local multiplied = properties.speed
				wheel('wheel_down')
				options.speed_step, options.speed_step_is_factor = step, factor
				require_equal(linear, 1.5); require_equal(multiplied, 2.25); require_equal(properties.speed, 1.5)
			end)
			test('speed drag tracks fractional movement and snaps half a notch away from the press', function()
				local item = speed_bar(1.25)
				item:set_coordinates(345, 300, 455, 342)
				local initial = point_at(item)
				down(); require_equal(properties.speed, 1.25)
				local function move(x)
					cursor:move(x - 0.5, cursor.y - 0.5)
				end
				move(396); require_equal(properties.speed, 1.25)
				assert(initial ~= item:render().text, 'notches did not follow a sub-step drag')
				move(395); require_equal(properties.speed, 1.35)
				assert(item:render().text:find('1.35x', 1, true), 'label waited for the speed observer')
				move(405); require_equal(properties.speed, 1.15)
				move(375); require_equal(properties.speed, 1.55)
				move(400); require_equal(properties.speed, 1.25)
				move(700); require_equal(properties.speed, 0.1)
				move(380); require_equal(properties.speed, 1.45)
				up(); move(410); require_equal(properties.speed, 1.45)
				speed_bar(19.95); down(); move(cursor.x - 20); require_equal(properties.speed, 20)
				up()
			end)
			test('right click cancels a speed drag and wheel input waits for release', function()
				local item = speed_bar(1.5)
				down(); wheel('wheel_up'); require_equal(properties.speed, 1.5)
				cursor:move(item.ax - 20, cursor.y)
				cursor:clear_zones(); item:render()
				local speed = properties.speed
				wheel('wheel_down')
				require_equal(properties.speed, speed)
				cursor:trigger('secondary_down', create_shortcut('secondary_down'))
				cursor:trigger('secondary_up', create_shortcut('secondary_up'))
				wheel('wheel_up'); require_equal(properties.speed, 1, 'released drag still covers the screen')
				cursor:move(item.ax + 10, cursor.y); up()
				require_equal(properties.speed, 1)
				require_equal(item.dragging, nil)
				wheel('wheel_down'); require_equal(properties.speed, 0.9)
			end)
			test('speed stays captured over the volume slider until release', function()
				local item = speed_bar(1.5)
				local volume = Elements.volume_slider
				down(); cursor:move((volume.ax + volume.bx) / 2, (volume.ay + volume.by) / 2)
				cursor:clear_zones()
				for _, element in Elements:ipairs() do
					if element == item or element == volume then element:render() end
				end
				local speed, before = properties.speed, #commands
				wheel('wheel_up')
				require_equal(properties.speed, speed)
				require_equal(#commands, before, 'wheel leaked into volume')
				up()
			end)
			test('bitrate button appears immediately before subtitles only for this supported file', function()
				speed_bar(1)
				local available = assert(fixture_messages['momoka-bitrate-available'])
				local open = assert(fixture_bindings['momoka-ui-bitrates'])
				local function button()
					for i, control in ipairs(Elements.controls.layout) do
						if control.element and control.element.tooltip == '选择码率' then
							local subtitles = Elements.controls.layout[i + 1].element
							require_equal(subtitles.tooltip, t('Subtitles'))
							require_equal(subtitles.ax - round(control.element.bx), options.controls_spacing)
							return control.element
						end
					end
				end
				assert(not button()); open()
				available('invalid'); assert(not button())
				available('yes'); local item = assert(button()); assert(item.enabled)
				point_at(item); down(); up(); advance(0.02)
				require_equal(count_command('command', 'script-binding uosc/momoka-ui-bitrates'), 1)
				open(); require_equal(commands[#commands][3], 'open')
				available('no'); assert(not button()); open()
				available('yes'); assert(button()); emit('start-file'); assert(not button()); open()
				require_equal(count_command('script-message', 'momoka-bitrates'), 1)
			end)
			local function chapter_controls(count)
				local chapters = {}
				for index = 1, count do chapters[index] = {time = index * 60} end
				properties.chapters = count
				fixture_observers['chapter-list']('chapter-list', chapters)
				local controls = {}
				for _, control in ipairs(Elements.controls.layout) do
					local item = control.element
					if item and item.enabled and item.tooltip then controls[item.tooltip] = item end
				end
				return controls['上一章节'], controls['下一章节']
			end
			test('chapter buttons flank speed as a pair only when there are multiple chapters', function()
				speed_bar(1)
				for _, count in ipairs({0, 2, 1, 3, 0}) do
					local left, right = chapter_controls(count)
					require_equal(left ~= nil, count > 1)
					require_equal(right ~= nil, count > 1)
					if left then
						local item = Elements.speed
						require_equal(item.ax - round(left.bx), options.controls_spacing)
						require_equal(right.ax - round(item.bx), options.controls_spacing)
					end
				end
				for width = 300, 560, 10 do
					display.width = width
					local left, right = chapter_controls(3)
					require_equal(left ~= nil, right ~= nil, 'unpaired buttons at width ' .. width)
					assert(not left or Elements.speed.enabled, 'chapter buttons without speed')
				end
				chapter_controls(0)
			end)
			test('chapter clicks stay within this file and leave episode controls separate', function()
				speed_bar(1)
				local left, right = chapter_controls(3)
				local function click(item)
					cursor:clear_zones(); point_at(item); down(); up(); advance(0.02)
				end
				properties.chapter = 1
				click(left); require_equal(properties.chapter, 0)
				click(left); require_equal(properties.chapter, 0)
				click(right); require_equal(properties.chapter, 1)
				click(right); require_equal(properties.chapter, 2)
				click(right); require_equal(properties.chapter, 2)
				properties.chapter = -1
				click(right); require_equal(properties.chapter, 0)
				properties.chapters = 1
				click(right); require_equal(properties.chapter, 0, 'stale button jumped after chapters disappeared')
				properties.chapters = 3
				point_at(right); down(); emit('start-file'); up(); advance(0.02)
				require_equal(properties.chapter, 0, 'release leaked to successor')
				require_equal(#commands, 0, 'chapter control sent a relative or episode command')
				click(Elements.controls.layout[1].element); click(Elements.controls.layout[2].element)
				require_equal(count_command('command', 'script-binding uosc/momoka-ui-prev'), 1)
				require_equal(count_command('command', 'script-binding uosc/momoka-ui-next'), 1)
				chapter_controls(0)
			end)
			test('file boundaries cancel speed and volume dragging without changing successor', function()
				local speed = speed_bar(1)
				assert(Elements.volume_slider, 'volume slider missing')
				local volume = Elements.volume_slider
				local handlers = #cursor.handlers.primary_up
				down(); volume.pressed = true
				assert(speed.dragging)
				local registered = #commands
				emit('start-file')
				require_equal(speed.dragging, nil); require_equal(volume.pressed, false)
				require_equal(#cursor.handlers.primary_up, handlers)
				cursor.x, cursor.y = 400, 0
				speed:on_global_mouse_move(); volume:on_global_mouse_move()
				require_equal(properties.speed, 1); require_equal(#commands, registered)
				point_at(speed); down(); volume.pressed = true; emit('end-file')
				require_equal(speed.dragging, nil); require_equal(volume.pressed, false)
				require_equal(#cursor.handlers.primary_up, handlers)
			end)
			test('timeline paused drag stays paused after cancellation', function()
				state.pause = true
				local item = Elements.timeline
				item:update_dimensions(); item:handle_cursor_down(); item:on_global_mouse_leave()
				require_equal(properties.pause, true)
			end)
			test('single picture click followed by a button retains its pause', function()
				down(); advance(0.05); up(); advance(0.1)
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400}, function() end)
				down(); advance(0.25)
				require_equal(count_command('cycle', 'pause'), 1)
			end)
			test('double picture click never toggles pause', function()
				down(); advance(0.05); up(); advance(0.1); down(); advance(0.05); up(); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 0)
			end)
			test('native window drag cancellation never pauses even within the click distance', function()
				down(); advance(0.05); cursor.x = cursor.x + 4; cancel_up(); advance(0.5); up(); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 0)
				require_equal(cursor.last_events.primary_down, nil)
			end)
			test('click after canceled drag starts a new gesture', function()
				down(); advance(0.05); cancel_up(); advance(0.05); down(); advance(0.05); up(); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 1)
			end)
			test('canceling a later control gesture retains the earlier picture click', function()
				down(); advance(0.05); up(); advance(0.05)
				cursor:zone('primary_click', {ax = 350, ay = 300, bx = 450, by = 400}, function() error('canceled click') end)
				down(); advance(0.05); cancel_up(); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 1)
			end)
			test('canceled release skips menu activation but runs release cleanup', function()
				local clicked, cleaned = 0, false
				cursor:zone('primary_up', display, function() clicked = clicked + 1 end)
				cursor:once('primary_up', function() cleaned = true end)
				down(); cancel_up()
				require_equal(clicked, 0); require_equal(cleaned, true)
			end)
			test('complex left binding preserves normal down and up with modifiers', function()
				properties['mouse-pos'] = {x = 400, y = 350, hover = true}
				local handler = cursor:create_primary_handler('ctrl')
				handler({event = 'down'}); advance(0.05); handler({event = 'repeat'}); handler({event = 'up'}); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 1)
			end)
			test('picture press cannot survive across a file boundary', function()
				down(); emit('start-file'); advance(0.05); canvas(); up(); advance(0.5)
				require_equal(count_command('cycle', 'pause'), 0)
			end)
			test('right edge submenu stays within the display', function()
				cursor.x, cursor.y = 1270, 300
				local item = menu({type = 'picture', momoka_anchor = true, items = {
					{title = 'Parent', items = {{title = 'Child', value = 1}}}
				}})
				item:select_index(1)
				local boxes = {}
				local original = assdraw.ass_new
				assdraw.ass_new = function()
					return setmetatable({}, {__index = function(_, name)
						if name == 'rect' then return function(_, ax, ay, bx, by, opts)
							if opts and (opts.color == options.menu_background_color
								or opts.color == options.menu_picture_background_color) then
								boxes[#boxes + 1] = {ax = ax, bx = bx}
							end
						end end
						return function() end
					end})
				end
				local ok, err = pcall(function() item:render() end)
				assdraw.ass_new = original
				assert(ok, err)
				require_equal(#boxes, 2)
				for _, box in ipairs(boxes) do assert(box.ax >= 0 and box.bx <= display.width, 'submenu outside display') end
				item:close(true)
			end)
			test('nested submenus keep opening left at the right screen edge', function()
				display.width, display.bx = 640, 640
				cursor.x, cursor.y = 630, 100
				local item = menu({type = 'picture', momoka_anchor = true, items = {
					{title = 'Parent', items = {{title = 'Child', items = {{title = 'Leaf', value = 1}}}}},
				}})
				item:select_index(1); item:activate_selected_item(); item:select_index(1)
				local panels = item:compute_layout()
				require_equal(#panels, 3)
				assert(panels[2].x < panels[1].x and panels[3].x < panels[2].x, 'submenu flipped over its ancestor')
				for _, panel in ipairs(panels) do assert(panel.x >= 0 and panel.x + panel.w <= display.width) end
			end)
			test('hovering an overlapping submenu does not change the covered parent row', function()
				display.width, display.bx = 640, 640
				cursor.x, cursor.y = 630, 100
				local item = menu({type = 'picture', momoka_anchor = true, items = {
					{title = 'Parent', items = {
						{title = 'Child', items = {{title = 'First', value = 1}, {title = 'Second', value = 2}}},
						{title = 'Covered sibling', value = 3},
					}},
				}})
				item:select_index(1); item:activate_selected_item(); item:select_index(1)
				local panels = item:compute_layout()
				cursor.x = panels[3].x + panels[3].w - 10
				cursor.y = panels[3].y + item.padding + item.item_height * 1.5
				item.mouse_nav = true; cursor.history:clear()
				item:render()
				require_equal(item.current.selected_index, 1)
				require_equal(#item:compute_layout(), 3)
			end)
			test('the gap between cascading menus cannot activate an item', function()
				local item, picked = menu({items = {{title = 'Parent', items = {{title = 'Child', value = 1}}}}})
				item:select_index(1); item:render()
				local panels = item.layout
				cursor.x = (panels[1].x + panels[1].w + panels[2].x) / 2
				cursor.y = panels[1].y + item.padding + item.item_height / 2
				item:update_proximity()
				item:handle_cursor_down(); item:handle_cursor_up()
				require_equal(picked(), nil)
				require_equal(item.current, item.root)
				require_equal(#item:compute_layout(), 2)
			end)
			test('submenu preview guard survives mouse navigation toward it', function()
				-- 2026-10-07 复刻参考菜单实拍抓的崩：预览面板表是 x/y/w/h，去程守卫把它喂给
				-- direction_to_rectangle_distance（要 ax/ay/bx/by）＝算 nil，uosc 脚本整只死掉。
				-- 钉住：mouse_nav 下悬停子菜单父行再渲染，必须活着（选中行被悬停改写是另一回事）。
				cursor.x, cursor.y = 640, 360
				cursor.history:clear()
				local item = menu({type = 'fixture', items = {
					{title = 'Parent', items = {{title = 'Child', value = 1}}},
					{title = 'Leaf', value = 2},
				}})
				item.mouse_nav = true
				item:select_index(1)
				local ok, err = pcall(function() item:render() end)
				assert(ok, 'render crashed with a hovered submenu row: ' .. tostring(err))
				item:close(true)
			end)
			test('file boundary closes stale menus and releases the curtain', function()
				menu(); emit('start-file')
				require_equal(Menu:is_open(), nil)
				require_equal(#Elements.curtain.dependents, 0)
			end)
			test('external track without title uses a fallback label', function()
				properties['track-list'] = {{type = 'sub', id = 1, external = true}}
				local open = create_select_tracklist_type_menu_opener({type = 'sub', prop = 'sid', title = 'Subtitles'})
				open()
				require_equal(Menu:is_open().current.items[1].value, 1)
			end)
			test('host shortcuts rebind and stay suspended while a menu owns input', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({['Ctrl+F9'] = 'toggle-pause', SPACE = ''}))
				assert(keys['Ctrl+F9'], 'new key not installed')
				keys.SPACE.callback()
				require_equal(count_command('script-message', 'momoka-shortcut'), 0)
				keys['Ctrl+F9'].callback()
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				menu()
				require_equal(keys['Ctrl+F9'], nil)
				fixture_messages['momoka-shortcuts'](utils.format_json({['Ctrl+F8'] = 'toggle-pause', SPACE = ''}))
				require_equal(keys['Ctrl+F8'], nil)
				Menu:close(true)
				assert(keys['Ctrl+F8'], 'menu close did not restore latest bindings')
				require_equal(keys['Ctrl+F9'], nil)
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('shortcut guide searches active names and keys, closes on rebind and never dispatches playback', function()
				local apply, show = fixture_messages['momoka-shortcuts'], fixture_messages['momoka-shortcut-guide']
				local data = utils.format_json({title = 'Shortcuts', items = {{title = 'Audio  Ctrl + A'}, {title = 'Help  F9'}}})
				for _, key in ipairs({'F1', 'F9'}) do
					apply(utils.format_json({[key] = 'open-shortcuts', SPACE = 'toggle-pause'}))
					show(data)
					local guide = assert(Menu:is_open('shortcut-guide'))
					guide:search_query_replace('Ctrl+A', nil, true)
					require_equal(#guide.current.items, 1)
					require_equal(guide.current.items[1].title, 'Audio  Ctrl + A')
					guide:handle_shortcut(create_shortcut('enter'), {event = 'press', is_mouse = false})
					assert(Menu:is_open('shortcut-guide'))
					keys[key].callback()
					assert(not Menu:is_open())
					assert(keys.SPACE and keys[key])
				end
				require_equal(count_command('script-message', 'momoka-shortcut'), 0)
				local current = menu()
				show(data)
				require_equal(Menu:is_open(), current)
				Menu:close(true)
				apply('{}')
			end)
			test('shortcut guide leaves search movement, deletion and Ctrl+F to the menu after rebinding', function()
				local apply, show = fixture_messages['momoka-shortcuts'], fixture_messages['momoka-shortcut-guide']
				local data = utils.format_json({title = 'Shortcuts', items = {{title = 'Audio track'}}})
				for _, key in ipairs({'Ctrl+LEFT', 'Ctrl+RIGHT', 'Ctrl+BS', 'Ctrl+DEL', 'Ctrl+f'}) do
					apply(utils.format_json({[key] = 'open-shortcuts'}))
					show(data)
					local guide = assert(Menu:is_open('shortcut-guide'))
					guide:search_query_replace('Audio track', nil, true)
					local search = guide.current.search
					if key == 'Ctrl+RIGHT' or key == 'Ctrl+DEL' then search.cursor = 0 end
					local before = search.cursor
					local binding = assert(keys[key] or keys[key:lower()])
					binding.callback({event = 'press', is_mouse = false})
					assert(Menu:is_open() == guide, key .. ' closed the guide instead of editing')
					if key == 'Ctrl+BS' or key == 'Ctrl+DEL' then assert(#search.query < #'Audio track')
					elseif key ~= 'Ctrl+f' then assert(search.cursor ~= before) end
					Menu:close(true)
				end
				apply('{}')
			end)
			test('shortcut guide preserves the query and cursor across skip offers and restores borrowed keys', function()
				local apply, show = fixture_messages['momoka-shortcuts'], fixture_messages['momoka-shortcut-guide']
				local normal = {F1 = 'open-shortcuts', ENTER = 'toggle-fullscreen', KP_ENTER = 'open-audio-menu'}
				local prompt = {F1 = 'dismiss-skip', ENTER = 'take-skip', KP_ENTER = 'take-skip'}
				local data = utils.format_json({title = 'Help', bindings = normal, items = {{title = 'Fullscreen  Enter'}, {title = 'Help  F1'}},
					prompt = {bindings = prompt, items = {{title = 'Skip  Enter'}, {title = 'Dismiss  F1'}}}})
				apply(utils.format_json(normal))
				show(data)
				local guide = assert(Menu:is_open('shortcut-guide'))
				guide:search_query_replace('Enter', nil, true)
				guide.current.search.cursor = 2
				for _, map in ipairs({prompt, normal, prompt}) do
					apply(utils.format_json(map))
					require_equal(Menu:is_open(), guide, 'skip transition closed the guide')
					require_equal(guide.current.search.query, 'Enter')
					require_equal(guide.current.search.cursor, 2)
					require_equal(#guide.current.items, 1)
					require_equal(guide.current.items[1].title, map == prompt and 'Skip  Enter' or 'Fullscreen  Enter')
				end
				keys.F1.callback()
				assert(not Menu:is_open())
				require_equal(count_command('script-message', 'momoka-shortcut'), 0)
				keys.F1.callback({event = 'press'})
				require_equal(commands[#commands][3], 'dismiss-skip')
				apply('{}')
			end)
			test('shortcut guide starts on the active skip rows and closes on a real rebind during the offer', function()
				local apply, show = fixture_messages['momoka-shortcuts'], fixture_messages['momoka-shortcut-guide']
				local normal = {F1 = 'open-shortcuts', DEL = 'chapter-remove'}
				local prompt = {F1 = 'open-shortcuts', DEL = 'dismiss-skip'}
				apply(utils.format_json(prompt))
				show(utils.format_json({title = 'Help', bindings = normal, items = {{title = 'Remove  Del'}},
					prompt = {bindings = prompt, items = {{title = 'Dismiss  Del'}}}}))
				local guide = assert(Menu:is_open('shortcut-guide'))
				require_equal(guide.current.items[1].title, 'Dismiss  Del')
				apply(utils.format_json(normal))
				require_equal(guide.current.items[1].title, 'Remove  Del')
				apply(utils.format_json({F9 = 'open-shortcuts', DEL = 'dismiss-skip'}))
				assert(not Menu:is_open() and not keys.F1 and keys.F9)
				local other = menu({type = 'shortcut-guide', items = {{title = 'Another script'}}})
				apply('{}')
				require_equal(Menu:is_open(), other)
				Menu:close(true)
			end)
			test('shortcut guide invalidates stale rows on changed bindings but keeps searches on identical pushes', function()
				local apply, show = fixture_messages['momoka-shortcuts'], fixture_messages['momoka-shortcut-guide']
				local data = utils.format_json({title = 'Shortcuts', items = {{title = 'Help'}}})
				apply(utils.format_json({F1 = 'open-shortcuts', SPACE = 'toggle-pause'}))
				show(data)
				local guide, old = assert(Menu:is_open('shortcut-guide')), keys.F1.callback
				guide:search_query_replace('Help', nil, true)
				apply(utils.format_json({SPACE = 'toggle-pause', F1 = 'open-shortcuts', F2 = ''}))
				require_equal(Menu:is_open(), guide)
				require_equal(guide.current.search.query, 'Help')
				apply(utils.format_json({F9 = 'open-shortcuts', SPACE = 'toggle-pause'}))
				assert(not Menu:is_open() and not keys.F1 and keys.F9 and keys.SPACE)
				show(data)
				old()
				assert(Menu:is_open('shortcut-guide'), 'a late old key closed the new guide')
				apply(utils.format_json({F9 = 'open-shortcuts'}))
				assert(not Menu:is_open() and not keys.SPACE)
				show(data)
				apply('{}')
				assert(not Menu:is_open() and not keys.F9)
			end)
			test('the focused video window receives media commands only with a media shortcut', function()
				local apply = fixture_messages['momoka-shortcuts']
				apply(utils.format_json({f = 'toggle-fullscreen'}))
				assert(not properties['input-media-keys'])
				apply(utils.format_json({['Ctrl+PLAYPAUSE'] = 'toggle-fullscreen'}))
				require_equal(properties['input-media-keys'], true)
				keys['Ctrl+PLAYPAUSE'].callback({event = 'press'})
				require_equal(commands[#commands][3], 'toggle-fullscreen')
				apply(utils.format_json({PLAYPAUSE = '', VOLUME_UP = 'volume-up'}))
				require_equal(properties['input-media-keys'], true)
				apply(utils.format_json({PLAYPAUSE = ''}))
				require_equal(properties['input-media-keys'], false)
			end)
			test('a bound media key never exposes the other mpv media commands', function()
				local apply = fixture_messages['momoka-shortcuts']
				apply(utils.format_json({['Ctrl+PLAYPAUSE'] = 'toggle-pin'}))
				local shield
				for _, command in ipairs(commands) do
					if command[1] == 'define-section' and command[2] == 'momoka-media-fallback' then shield = command[3] end
				end
				keys['Ctrl+PLAYPAUSE'].callback({event = 'press'})
				require_equal(commands[#commands][3], 'toggle-pin')
				menu()
				local menu_releases_shield = count_command('disable-section', 'momoka-media-fallback')
				Menu:close(true)
				apply('{}')
				assert(shield, 'stock media commands were exposed')
				for _, key in ipairs({'STOP', 'VOLUME_UP', 'Ctrl+Alt+Shift+STOP', 'PLAYPAUSE'}) do
					assert(('\n' .. shield .. '\n'):find('\n' .. key .. ' ignore\n', 1, true), 'missing fallback for ' .. key)
				end
				require_equal(count_command('enable-section', 'momoka-media-fallback'), 1, 'fallback was not activated')
				require_equal(menu_releases_shield, 0, 'opening a menu removed media fallback')
				require_equal(count_command('disable-section', 'momoka-media-fallback'), 1, 'last media unbind left fallback active')
			end)
			test('selection menu keys open once per press and yield to an open menu', function()
				local apply = fixture_messages['momoka-shortcuts']
				local pickups = {
					['Ctrl+a'] = 'open-audio-menu', c = 'open-chapter-menu', ['Ctrl+b'] = 'open-version-menu',
					['Ctrl+m'] = 'open-danmaku-menu', ['Ctrl+q'] = 'open-queue-menu', ['Ctrl+e'] = 'open-speed-menu',
				}
				apply(utils.format_json(pickups))
				for key, action in pairs(pickups) do
					local before = #commands
					for _, event in ipairs({'down', 'repeat', 'up'}) do keys[key].callback({event = event}) end
					require_equal(#commands, before + 1)
					require_equal(commands[#commands][3], action)
				end
				local original = keys['Ctrl+a']
				menu()
				assert(keys['Ctrl+a'] ~= original, 'menu left player shortcut installed')
				Menu:close(true)
				keys['Ctrl+a'].callback({event = 'press'})
				require_equal(commands[#commands][3], 'open-audio-menu')
				apply('{}')
			end)
			test('rotation binds and sends its numeric action id', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({
					['Ctrl+Alt+4'] = 'vf-rotate-180', ['F9'] = 'vf-rotate-180',
					['Ctrl+Alt+3'] = 'vf-flip-horizontal',
				}))
				local installed, rebound = keys['Ctrl+Alt+4'], keys.F9
				keys['Ctrl+Alt+3'].callback({event = 'down'})
				require_equal(commands[#commands][3], 'vf-flip-horizontal')
				fixture_messages['momoka-shortcuts']('{}')
				assert(installed and rebound, 'numeric action id was dropped')
				installed.callback({event = 'down'})
				rebound.callback({event = 'down'})
				require_equal(commands[#commands - 1][3], 'vf-rotate-180')
				require_equal(commands[#commands][3], 'vf-rotate-180')
			end)
			test('short seek reports each down and release without repeating or losing a rapid tap', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'seek-forward', LEFT = 'seek-backward'}))
				local before = #commands
				for _, motion in ipairs({'down', 'repeat', 'up', 'down', 'up', 'press'}) do
					keys.RIGHT.callback({event = motion})
				end
				keys.LEFT.callback({event = 'down'})
				keys.LEFT.callback({event = 'up', canceled = true})
				local expected = {
					{'momoka-seek-key-down', 'seek-forward'}, {'momoka-seek-key-up', 'seek-forward'},
					{'momoka-seek-key-down', 'seek-forward'}, {'momoka-seek-key-up', 'seek-forward'},
					{'momoka-shortcut', 'seek-forward'},
					{'momoka-seek-key-down', 'seek-backward'}, {'momoka-seek-key-up', 'seek-backward'},
				}
				local actual = #commands - before
				fixture_messages['momoka-shortcuts']('{}')
				require_equal(actual, #expected, 'short seek sent a redundant command')
				for i, message in ipairs(expected) do
					require_equal(commands[before + i][2], message[1])
					require_equal(commands[before + i][3], message[2])
				end
			end)
			test('short seek releases on rebind or menu ownership', function()
				local function map(action)
					fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = action, f = 'toggle-fullscreen'}))
				end
				map('seek-forward')
				keys.RIGHT.callback({event = 'down'})
				local before = #commands
				map('seek-forward')
				require_equal(#commands, before, 'unchanged mapping interrupted an active seek')
				map('toggle-pin')
				require_equal(commands[#commands][2], 'momoka-seek-key-up', 'rebind left a seek active')
				require_equal(commands[#commands][3], 'seek-forward')
				map('seek-backward')
				keys.RIGHT.callback({event = 'down'})
				menu()
				local release
				for _, command in ipairs(commands) do
					if command[2] == 'momoka-seek-key-up' then release = command[3] end
				end
				Menu:close(true)
				fixture_messages['momoka-shortcuts']('{}')
				require_equal(release, 'seek-backward', 'menu left a seek active')
			end)
			test('menu blocks mpv fallback keys and preserves navigation', function()
				properties['input-bindings'] = {{key = 'SPACE'}, {key = 'q'}, {key = 'DOWN'},
					{key = 'MBTN_LEFT'}, {key = 'WHEEL_DOWN'}, {key = 'CLOSE_WIN'}}
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = ''}))
				local _, selected = menu()
				local space, quit = keys.SPACE, keys.q
				local has_mouse_or_close_override = keys.MBTN_LEFT or keys.WHEEL_DOWN or keys.CLOSE_WIN
				if space and quit then
					local before = #commands
					space.callback({event = 'down'})
					quit.callback({event = 'down'})
					require_equal(#commands, before)
				end
				keys.down.callback({event = 'down'})
				keys.enter.callback({event = 'down'})
				require_equal(selected(), 2)
				Menu:close(true)
				local leftover_quit = keys.q
				local stored_space = keys.SPACE
				fixture_messages['momoka-shortcuts']('{}')
				assert(space and quit, 'an unclaimed key reached mpv built-ins during the menu')
				assert(stored_space and not leftover_quit, 'closing menu left a stale keyboard guard')
				assert(not has_mouse_or_close_override, 'menu swallowed mouse or window events')
			end)
			local function skip_window(width, height, scale, full)
				display.width, display.height, display.bx, display.by = width, height, width, height
				state.scale, state.fullormaxed = scale, full or false
				Elements:trigger('display')
			end
			local function skip_fixture(name, run)
				test(name, function()
					local audio, volume, maximum, side = state.has_audio, state.volume, state.volume_max, options.volume
					state.has_audio, state.volume, state.volume_max, options.volume = true, 50, 100, 'right'
					local border = state.border
					state.border = false
					Elements.top_bar:decide_enabled()
					local ok, reason = pcall(run, Elements.skip_button, Elements.volume)
					fixture_messages['momoka-skip-offer']('')
					state.has_audio, state.volume, state.volume_max, options.volume = audio, volume, maximum, side
					state.border = border
					Elements.top_bar:decide_enabled()
					skip_window(1280, 720, 1)
					if not ok then error(reason) end
				end)
			end
			local function preview_window(name, run)
				skip_fixture(name, function(button, rail)
					local item, mt = Elements.timeline, getmetatable(assdraw.ass_new())
					local tooltip, rect = mt.tooltip, mt.rect
					local saved = {'time_human', 'destination_time_human', 'chapters', 'chapter_ranges', 'speed', 'ab_loop_a', 'ab_loop_b'}
					local prior = {}; for _, key in ipairs(saved) do prior[key] = state[key] end
					local forced, hovered = item.forced_visibility, item.is_hovered
					local old_thumbnail, has_thumbnail = thumbnail, item.has_thumbnail
					local boxes, label, line
					mt.tooltip = function(self, anchor, value, opts)
						label = value
						local pos = tooltip(self, anchor, value, opts)
						label = nil
						return pos
					end
					mt.rect = function(self, ax, ay, bx, by, opts)
						if label or (type(opts.opacity) == 'table' and opts.opacity.main == config.opacity.thumbnail and opts.border == 1) then
							boxes[#boxes + 1] = {label or 'thumbnail', ax, ay, bx, by}
						elseif opts.opacity == 0.33 then line = (ax + bx) / 2 end
						return rect(self, ax, ay, bx, by, opts)
					end
					local function draw(x, title, width, height)
						boxes, line = {}, nil
						state.chapters = title and serialize_chapters({{time=0,title=title}}) or {}
						thumbnail = {disabled=false, width=width or 0, height=height or 0}
						cursor:clear_zones()
						cursor.x, cursor.y = x, (item.ay + item.by) / 2
						Elements:update_proximities()
						local rendered = item:render()
						button:render()
						assert(rendered and rendered.text ~= '', 'missing timeline')
						assert(#boxes >= 1, 'missing preview')
						require_equal(line, x, 'timeline cursor must remain on the pointer')
						return boxes, rendered.text
					end
					item.forced_visibility = 1
					state.time_human, state.destination_time_human, state.speed = '01:40', '15:00', 1
					state.chapter_ranges, state.ab_loop_a, state.ab_loop_b = {}, nil, nil
					local ok, reason = pcall(run, button, rail, draw)
					mt.tooltip, mt.rect = tooltip, rect
					item.forced_visibility, item.is_hovered = forced, hovered
					thumbnail, item.has_thumbnail = old_thumbnail, has_thumbnail
					for _, key in ipairs(saved) do state[key] = prior[key] end
					if not ok then error(reason) end
				end)
			end
			local function clear_preview(button, boxes)
				local gap = round(8 * state.scale)
				for _, box in ipairs(boxes) do
					local title, ax, ay, bx, by = unpack(box)
					assert(ax >= 0 and ay >= 0 and bx <= display.width and by <= Elements.timeline.ay, title .. ' off screen')
					assert(bx <= button.ax - gap or ax >= button.bx + gap or by <= button.ay - gap or ay >= button.by + gap,
						table.concat(box, ' ') .. ' intersects skip ' .. table.concat({button.ax, button.ay, button.bx, button.by}, ' '))
				end
			end
			preview_window('skip preview preserves pointer, seek target and title under scale and resize', function(button, _, draw)
				local title = '第二章'
				for _, s in ipairs({{760,500,1}, {1920,1080,1.3,true}, {950,625,1.25}, {2280,1500,1.95,true}, {1520,1000,2}}) do
					skip_window(unpack(s))
					local x = display.width - round(26 * state.scale)
					local prior = draw(x, title)
					local left = draw(display.width / 4, title)
					local time_only = draw(x)
					fixture_messages['momoka-skip-offer']('跳过片尾')
					local boxes, rendered = draw(x, title)
					require_equal(#boxes, 2)
					require_equal(boxes[1][1], prior[1][1])
					require_equal(boxes[2][1], title)
					assert(rendered:find(title, 1, true), 'chapter text omitted')
					clear_preview(button, boxes)
					down(); up()
					local seek = commands[#commands]
					require_equal(seek[1], 'seek')
					require_equal(seek[3], 'absolute+exact')
					assert(math.abs(seek[2] - (x - 0.5) * 1000 / (display.width - 1)) < 0.001, 'seek moved with label')
					require_equal(count_command('script-message', 'momoka-skip-take'), 0)
					require_equal(table.concat(draw(x)[1], ' '), table.concat(time_only[1], ' '), 'isolated time moved')
					local other = draw(display.width / 4, title)
					for i, box in ipairs(other) do require_equal(table.concat(box, ' '), table.concat(left[i], ' ')) end
					fixture_messages['momoka-skip-offer']('')
					for i, box in ipairs(draw(x, title)) do require_equal(table.concat(box, ' '), table.concat(prior[i], ' ')) end
				end
			end)
			preview_window('skip preview keeps wrapped title and optional thumbnail in a narrow window', function(button, _, draw)
				local title = '第二章 微风吹过的地方 一起去散步 好邻居们遇见了山林的守望者'
				skip_window(320, 300, 1)
				fixture_messages['momoka-skip-offer']('跳过片头')
				local x = button.bx - 6
				local boxes = draw(x, title, 160, 90)
				require_equal(#boxes, 3)
				require_equal(boxes[2][1], 'thumbnail')
				assert(boxes[3][1]:find('第二章', 1, true) and boxes[3][1]:find('守望者', 1, true), 'lost chapter')
				clear_preview(button, boxes)
				local thumb = commands[#commands]
				require_equal(thumb[3], 'thumb')
				assert(math.abs(thumb[4] - (x - 0.5) * 1000 / 319) < 0.001, 'thumbnail time changed')
				assert(thumb[5] > boxes[2][2] and thumb[6] > boxes[2][3], 'thumbnail detached from border')
				local restricted = draw(x, title, 480, 270)
				require_equal(#restricted, 2)
				require_equal(commands[#commands][3], 'clear', 'oversize thumbnail left behind')
				clear_preview(button, restricted)
				local resumed = draw(x, title, 160, 90)
				require_equal(#resumed, 3)
				clear_preview(button, resumed)
			end)
			preview_window('skip preview remains clear on consecutive one-pixel height changes', function(button, _, draw)
				fixture_messages['momoka-skip-offer']('Skip credits')
				for h = 380, 240, -1 do
					skip_window(560, h, 1)
					local x = button.bx - 3
					local before = button.bx
					local boxes = draw(x, 'Chapter 3', 160, 90)
					require_equal(#boxes, 3)
					clear_preview(button, boxes)
					require_equal(button.bx, before)
					require_equal(Elements.controls.ay - button.by, 12)
					for i, box in ipairs(draw(x, 'Chapter 3', 160, 90)) do
						require_equal(table.concat(box, ' '), table.concat(boxes[i], ' '), 'preview oscillates')
					end
				end
			end)
			preview_window('skip preview keeps a long unbroken caption visible inside the viewport', function(button, _, draw)
				local title = '第二章微风吹过的地方一起去散步好邻居们遇见了山林的守望者'
				for _, s in ipairs({{320,300,1}, {400,375,1.25}, {640,600,2}}) do
					skip_window(unpack(s))
					fixture_messages['momoka-skip-offer']('跳过片尾')
					local boxes = draw(button.bx - 3, title)
					require_equal(#boxes, 2)
					clear_preview(button, boxes)
					require_equal((boxes[2][1]:gsub('\239\187\191\\N', '')), title, 'truncated or repeated chapter text')
				end
				skip_window(320, 200, 1)
				local tiny = draw(button.bx - 3, title:rep(8), 160, 90)
				require_equal(#tiny, 2)
				assert(tiny[2][1]:find('…', 1, true), 'missing overflow indicator')
				clear_preview(button, tiny)
			end)
			skip_fixture('skip opening and credits align at window and fullscreen scale without moving the rail', function(button, rail)
				for _, sample in ipairs({{760, 500, 1, '跳过片头'}, {1100, 680, 1, 'Skip credits'}, {1920, 1080, 1.3, '跳过片尾', true}}) do
					local width, height, scale, caption, full = unpack(sample)
					skip_window(width, height, scale, full)
					local top, bottom = rail.ay, rail.by
					fixture_messages['momoka-skip-offer'](caption)
					require_equal(button.by - button.ay, round(40 * scale), 'skip target height')
					require_equal(button.font_size, round(14 / 0.75 * scale), 'skip icon and caption font')
					require_equal(button.bx, rail.bx, 'skip and volume must share the right edge')
					require_equal(Elements.controls.ay - button.by, round(12 * scale), 'skip gap above controls')
					assert(button.ax >= 0 and button.ay >= rail.by + round(8 * scale), 'skip overlaps volume')
					assert(point_at(button):find(caption, 1, true), 'render omitted caption')
					require_equal(rail.ay, top); require_equal(rail.by, bottom)
					fixture_messages['momoka-skip-offer']('')
					assert(not button:render(), 'empty offer should not draw')
					require_equal(rail.ay, top); require_equal(rail.by, bottom)
				end
			end)
			skip_fixture('skip and volume stay separated through consecutive one-pixel resizes and left placement', function(button, rail)
				skip_window(560, 500, 1)
				fixture_messages['momoka-skip-offer']('跳过片尾')
				local last = button.bx
				for height = 499, 200, -1 do
					skip_window(560, height, 1)
					assert(math.abs(last - button.bx) <= 1, 'skip jumped at ' .. height)
					last = button.bx
					local room = Elements.controls.ay - Elements.top_bar.by
					require_equal(rail.enabled, round(room * 0.8) > 80, 'volume visibility at ' .. height)
					if rail.enabled then
						assert(rail.ay >= Elements.top_bar.by and rail.by <= Elements.controls.ay, 'rail outside viewport')
						assert(rail.slider.by - rail.slider.ay > 40 and rail.by - rail.mute_ay == 40, 'small hot zone')
						assert(button.ay >= rail.by + 8 or button.bx <= rail.ax - 8, 'overlap at ' .. height)
					end
				end
				options.volume = 'left'
				skip_window(560, 340, 1)
				local available = Elements.controls.ay - Elements.top_bar.by
				require_equal(rail.by - rail.ay, round(available * 0.8), 'left volume must retain its full length')
				assert(rail.bx < button.ax and display.width - button.bx <= 22, 'left volume displaced skip')
			end)
			skip_fixture('skip retains hit clearance when DPI and fullscreen scale change near the short window boundary', function(button, rail)
				fixture_messages['momoka-skip-offer']('Skip intro')
				for _, dpi in ipairs({1, 1.25, 1.5, 2}) do
					for _, full in ipairs({false, true}) do
						local scale = dpi * (full and 1.3 or 1)
						local width = round(760 * scale)
						skip_window(width, round(500 * scale), scale, full)
						local size, gap = round(40 * scale), round(8 * scale)
						local occupied = display.height - Elements.controls.ay + Elements.top_bar.by
						local edge = size * 3 + 1 + round(12 * scale) + 2 * gap + occupied
						local last
						for height = edge + size + gap + 1, edge - 1, -1 do
							skip_window(width, height, scale, full)
							assert(not last or math.abs(button.bx - last) <= 1, 'one-pixel resize jumped at scale ' .. scale)
							last = button.bx
							require_equal(button.by - button.ay, size)
							require_equal(Elements.controls.ay - button.by, round(12 * scale))
							assert(button.bx <= rail.ax - gap or button.ay >= rail.by + gap, 'scaled skip hit area overlaps rail')
						end
					end
				end
			end)
			skip_fixture('skip hit area is distinct from mute and both volume endpoints in a short window', function(button, rail)
				skip_window(320, 300, 1)
				fixture_messages['momoka-skip-offer']('跳过片头')
				assert(rail.enabled and rail.slider.enabled, 'volume missing in short window')
				assert(button.ax >= 0 and (button.bx <= rail.ax - 8 or button.ay >= rail.by + 8), 'skip hot zone overlaps volume')
				local function click(x, y)
					cursor:clear_zones()
					cursor.x, cursor.y = x, y
					Elements:update_proximities()
					button:render(); rail:render(); rail.slider:render()
					down(); up(); advance(0.02)
				end
				local function last_volume()
					for i = #commands, 1, -1 do
						local command = commands[i]
						if command[1] == 'no-osd' and command[2] == 'set' and command[3] == 'volume' then
							return command[4]
						end
					end
				end
				local x = (rail.ax + rail.bx) / 2
				click(x, rail.slider.ay)
				require_equal(last_volume(), 100)
				click(x, rail.slider.by - 1)
				require_equal(last_volume(), 0)
				click(x, (rail.mute_ay + rail.by) / 2)
				require_equal(count_command('cycle', 'mute'), 1)
				require_equal(count_command('script-message', 'momoka-skip-take'), 0)
				click(button.bx - 2, button.by - 2)
				require_equal(count_command('script-message', 'momoka-skip-take'), 1)
				require_equal(count_command('cycle', 'mute'), 1)
				require_equal(count_command('no-osd', 'set'), 2)
				require_equal(count_command('cycle', 'pause'), 0)
			end)
			test('skip prompt borrows a custom key and restores the ordinary action', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = 'toggle-pause', ESC = 'exit-fullscreen-or-stop', ENTER = '', DEL = ''}))
				keys.SPACE.callback()
				require_equal(commands[#commands][3], 'toggle-pause')
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = 'take-skip', ESC = 'dismiss-skip', ENTER = '', DEL = ''}))
				fixture_messages['momoka-skip-offer']('Skip intro')
				keys.SPACE.callback()
				require_equal(commands[#commands][3], 'take-skip')
				keys.ESC.callback()
				require_equal(commands[#commands][3], 'dismiss-skip')
				require_equal(count_command('keybind'), 0, 'prompt should not bind fixed ENTER or DEL')
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = 'toggle-pause', ESC = 'exit-fullscreen-or-stop', ENTER = '', DEL = ''}))
				fixture_messages['momoka-skip-offer']('')
				keys.SPACE.callback()
				require_equal(commands[#commands][3], 'toggle-pause')
				keys.ESC.callback()
				require_equal(commands[#commands][3], 'exit-fullscreen-or-stop')
				require_equal(count_command('keybind'), 0)
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('skip prompt key replacement and clearing use only the latest host mapping', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({ENTER = 'take-skip', KP_ENTER = 'take-skip', DEL = 'dismiss-skip'}))
				fixture_messages['momoka-skip-offer']('Skip intro')
				keys.KP_ENTER.callback()
				require_equal(commands[#commands][3], 'take-skip')
				fixture_messages['momoka-shortcuts'](utils.format_json({['Ctrl+F8'] = 'take-skip', ENTER = '', DEL = ''}))
				require_equal(keys.KP_ENTER, nil, 'rebound confirm left the keypad alias active')
				local before = count_command('script-message', 'momoka-shortcut')
				keys.ENTER.callback()
				require_equal(count_command('script-message', 'momoka-shortcut'), before)
				keys['Ctrl+F8'].callback()
				require_equal(commands[#commands][3], 'take-skip')
				fixture_messages['momoka-shortcuts'](utils.format_json({ENTER = '', DEL = ''}))
				require_equal(keys['Ctrl+F8'], nil)
				fixture_messages['momoka-skip-offer']('')
				require_equal(count_command('keybind'), 0)
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('skip key remains consumed until release after restoring a repeating action', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'take-skip'}))
				keys.RIGHT.callback({event = 'down'})
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				assert(keys.RIGHT.flags.complex, 'skip key cannot observe release')
				keys.RIGHT.callback({event = 'up', canceled = true})
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'seek-forward-long'}))
				keys.RIGHT.callback({event = 'repeat'})
				require_equal(count_command('script-message', 'momoka-shortcut'), 1, 'same hold escaped to seek')
				keys.RIGHT.callback({event = 'up'})
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				keys.RIGHT.callback({event = 'down'})
				keys.RIGHT.callback({event = 'repeat'})
				require_equal(count_command('script-message', 'momoka-shortcut'), 3, 'ordinary seek lost repeat')
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('a delayed skip repeat cannot reach another key after binding replacement', function()
				-- mpv 270367e8af input/input.c keeps the down command for repeats;
				-- player/lua/defaults.lua dispatches that command by its original binding name.
				local function dispatch_name(name, event)
					for _, binding in pairs(keys) do
						if binding.name == name then binding.callback({event = event}); return end
					end
				end
				fixture_messages['momoka-shortcuts'](utils.format_json({q = 'take-skip'}))
				local held_name = keys.q.name
				dispatch_name(held_name, 'down')
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'seek-forward-long'}))
				dispatch_name(held_name, 'repeat')
				local after_repeat = count_command('script-message', 'momoka-shortcut')
				dispatch_name(held_name, 'up')
				keys.RIGHT.callback({event = 'down'})
				keys.RIGHT.callback({event = 'repeat'})
				local after_new_press = count_command('script-message', 'momoka-shortcut')
				fixture_messages['momoka-shortcuts']('{}')
				require_equal(after_repeat, 1, 'old skip binding name was reused by another key')
				require_equal(after_new_press, 3, 'new physical key lost its own repeat')
			end)
			test('file boundaries clear a previous skip key hold', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'take-skip'}))
				keys.RIGHT.callback({event = 'down'})
				emit('start-file')
				fixture_messages['momoka-shortcuts'](utils.format_json({RIGHT = 'seek-forward-long'}))
				keys.RIGHT.callback({event = 'repeat'})
				require_equal(commands[#commands][3], 'seek-forward-long', 'new file retained a stale skip hold')
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('skip key release never activates a restored pause and modal ownership clears its hold', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = 'dismiss-skip'}))
				keys.SPACE.callback({event = 'down'})
				fixture_messages['momoka-shortcuts'](utils.format_json({SPACE = 'toggle-pause'}))
				keys.SPACE.callback({event = 'up'})
				require_equal(count_command('script-message', 'momoka-shortcut'), 1, 'release activated pause')
				fixture_messages['momoka-shortcuts'](utils.format_json({DOWN = 'dismiss-skip'}))
				keys.DOWN.callback({event = 'down'})
				menu()
				fixture_messages['momoka-shortcuts'](utils.format_json({DOWN = 'volume-down'}))
				Menu:close(true)
				keys.DOWN.callback({event = 'repeat'})
				require_equal(commands[#commands][3], 'volume-down', 'menu retained stale skip ownership')
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('OEM punctuation shortcuts accept exact keys and canonical modifiers', function()
				local values = {
					['-'] = 'video-zoom-out', ['='] = 'video-zoom-in', [','] = 'frame-backward',
					['.'] = 'frame-forward', ['`'] = 'toggle-stats', [';'] = 'toggle-mute',
					['/'] = 'toggle-fullscreen', ["'"] = 'toggle-pause', ['\\'] = 'toggle-pin',
					['Ctrl+-'] = 'video-zoom-out',
					['Alt+='] = 'video-zoom-in', ['Ctrl+Shift+,'] = 'frame-backward',
					['Ctrl+Alt+.'] = 'frame-forward', ['Ctrl+Alt+Shift+`'] = 'toggle-stats',
					['KP7'] = 'seek-forward', ['KP_ENTER'] = 'toggle-pause', ['F24'] = 'toggle-mute',
					['VOLUME_UP'] = 'volume-up', ['PLAYPAUSE'] = 'toggle-pause',
					['GO_BACK'] = 'previous-episode', ['MUTE'] = 'toggle-mute', ['KP_LEFT'] = 'seek-backward',
					['RECORD'] = 'screenshot', ['CHANNEL_UP'] = 'chapter-next',
					['Ctrl+ESC'] = 'toggle-pin', ['TAB'] = 'toggle-pin', ['CAPS_LOCK'] = 'toggle-mute',
				}
				fixture_messages['momoka-shortcuts'](utils.format_json(values))
				for key in pairs(values) do
					if not keys[key] then error('missing punctuation binding ' .. key) end
				end
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('layout-specific punctuation and Unicode bind only valid printable scalars', function()
				local accepted = {'SHARP', 'Ctrl+SHARP', '0xA1', 'Ctrl+0x00E9', '0x1F600'}
				local rejected = {'0x0A', 'Ctrl+0x0085', '0xD800', '0xDFFF', '0xFDD0', '0xFFFF',
					'0x110000', '0xgg', '0x0021;quit'}
				local values = {}
				for _, key in ipairs(accepted) do values[key] = 'toggle-pin' end
				for _, key in ipairs(rejected) do values[key] = 'toggle-pin' end
				fixture_messages['momoka-shortcuts'](utils.format_json(values))
				local installed = {}
				for key in pairs(values) do installed[key] = keys[key] ~= nil end
				fixture_messages['momoka-shortcuts']('{}')
				for _, key in ipairs(accepted) do assert(installed[key], 'valid key rejected ' .. key) end
				for _, key in ipairs(rejected) do assert(not installed[key], 'invalid key accepted ' .. key) end
			end)
			test('host volume readout flashes only the volume element', function()
				local ids = {'volume', 'timeline', 'controls', 'top_bar'}
				local original, flashes = {}, {}
				for _, id in ipairs(ids) do
					if Elements[id] then
						original[id] = Elements[id].flash
						Elements[id].flash = function() flashes[id] = (flashes[id] or 0) + 1 end
					end
				end
				fixture_messages['flash-elements']('volume')
				for id, flash in pairs(original) do Elements[id].flash = flash end
				require_equal(flashes.volume, 1, 'volume readout did not flash')
				for _, id in ipairs({'timeline', 'controls', 'top_bar'}) do
					require_equal(flashes[id] or 0, 0, id .. ' flashed with the volume rail')
				end
			end)
			test('host shortcuts reject compound key injection and malformed modifiers', function()
				local values = {
					['x;quit'] = 'toggle-pause', ['Ctrl+Ctrl+x'] = 'toggle-pause',
					['Alt+Ctrl+x'] = 'toggle-pause', ['Ctrl++x'] = 'toggle-pause',
					['F25'] = 'toggle-pause', ['LEFT RIGHT'] = 'toggle-pause',
					['Ctrl+'] = 'toggle-pause', ['x\nquit'] = 'toggle-pause',
					['Ctrl+F9'] = 'toggle-pause',
				}
				fixture_messages['momoka-shortcuts'](utils.format_json(values))
				for key in pairs(values) do
					if key ~= 'Ctrl+F9' and keys[key] then error('unsafe key accepted ' .. key) end
				end
				if not keys['Ctrl+F9'] then error('valid key was lost') end
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('new adjustment shortcuts repeat but reset and loop actions fire once', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({
					['Alt+LEFT'] = 'video-pan-left', ['Ctrl+['] = 'video-zoom-out',
					['Shift+UP'] = 'subtitle-position-up', ['Alt+]'] = 'subtitle-scale-up',
					['Ctrl+RIGHT'] = 'subtitle-seek-next', ['Ctrl+HOME'] = 'video-pan-reset',
					['Shift+l'] = 'clear-ab-loop', l = 'toggle-ab-loop', ['Ctrl+3'] = 'speed-double'
				}))
				for _, key in ipairs({'Alt+LEFT', 'Ctrl+[', 'Shift+UP', 'Alt+]', 'Ctrl+RIGHT'}) do
					assert(keys[key] and keys[key].flags.repeatable, key .. ' cannot repeat')
				end
				for _, key in ipairs({'Ctrl+HOME', 'Shift+l', 'l', 'Ctrl+3'}) do
					assert(keys[key] and not keys[key].flags.repeatable, key .. ' repeats a reset or toggle')
				end
				keys['Alt+LEFT'].callback()
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				require_equal(commands[#commands][3], 'video-pan-left')
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('closing a menu re-enables unchanged host bindings', function()
				fixture_messages['momoka-shortcuts'](utils.format_json({p = 'previous-episode'}))
				menu(); Menu:close(true)
				assert(keys.p, 'unchanged binding not restored')
				keys.p.callback()
				require_equal(count_command('script-message', 'momoka-shortcut'), 1)
				fixture_messages['momoka-shortcuts']('{}')
			end)
			test('stats button follows overlay visibility and cycles through the script', function()
				local visible = assert(fixture_messages['momoka-stats-visible'], 'missing stats visibility receiver')
				local stats
				for _, control in ipairs(Elements.controls.layout) do
					if control.element and control.element.icon == 'analytics' then stats = control.element end
				end
				assert(stats and not stats.active, 'missing or active stats before first click')
				stats:handle_cursor_click(); advance(0.02)
				require_equal(count_command('command', 'script-binding stats/cycle-stats'), 1)
				visible('yes')
				assert(stats.active, 'stats highlight missing')
				visible('no')
				assert(not stats.active, 'stats highlight stuck after close')
			end)
			test('danmaku control follows host capability and file boundaries', function()
				fixture_messages['momoka-danmaku-visibility']('yes')
				assert(state.has_danmaku, 'configured danmaku button is hidden')
				fixture_messages['momoka-danmaku-visibility']('no')
				assert(not state.has_danmaku, 'disabled danmaku button remains visible')
				fixture_messages['momoka-danmaku-visibility']('yes')
				emit('start-file')
				assert(not state.has_danmaku, 'file switch retained previous capability')
			end)
			test('danmaku toggle is separate from matching and follows the host show state', function()
				local shown = fixture_messages['momoka-danmaku-shown']
				assert(shown, 'host show state has no receiver')
				fixture_messages['momoka-danmaku-visibility']('yes')
				shown('yes')
				local toggle
				for _, control in ipairs(Elements.controls.layout) do
					if control.element and control.element.tooltip == '关闭弹幕' then toggle = control.element end
				end
				assert(toggle and toggle.active, 'shown danmaku has no active toggle button')
				local matching = false
				for _, control in ipairs(Elements.controls.layout) do
					if control.element and control.element.tooltip == '弹幕设置' then matching = true end
				end
				assert(matching, 'adding the toggle removed the matching button')
				toggle:handle_cursor_click(); advance(0.02)
				require_equal(count_command('command', 'script-message momoka-shortcut toggle-danmaku'), 1)
				require_equal(count_command('script-message', 'momoka-danmaku-menu'), 0, 'toggle opened matching')
				shown('no')
				assert(not toggle.active, 'hidden danmaku retained the active highlight')
				require_equal(toggle.tooltip, '开启弹幕')
				local visible = false
				for _, control in ipairs(Elements.controls.layout) do
					if control.element == toggle then visible = true end
				end
				assert(visible, 'show off hid the recovery toggle')
				for _, scale in ipairs({1, 1.3}) do
					state.scale = scale
					for _, width in ipairs({1100, 760, 420, 360}) do
						display.width, display.bx = width, width
						Elements.controls:reflow()
						assert(toggle.enabled and toggle.ax >= 0 and toggle.bx <= width,
							'narrow toggle: width=' .. width .. ' scale=' .. scale .. ' enabled=' .. tostring(toggle.enabled) .. ' bounds=' .. toggle.ax .. '-' .. toggle.bx)
					end
				end
				toggle:handle_cursor_click(); advance(0.02)
				require_equal(count_command('command', 'script-message momoka-shortcut toggle-danmaku'), 2)
				fixture_messages['momoka-danmaku-visibility']('no')
				for _, control in ipairs(Elements.controls.layout) do
					assert(control.element ~= toggle, 'disabled service retained its toggle')
				end
				fixture_messages['momoka-danmaku-visibility']('yes')
				shown('no')
				assert(not toggle.active and toggle.tooltip == '开启弹幕', 'restoring capability erased the show preference')
			end)
			test('losing danmaku capability closes an open picture menu and releases its input', function()
				fixture_messages['momoka-danmaku-visibility']('yes')
				menu({type = 'picture', items = {{title = 'Danmaku settings', value = 1}}})
				fixture_messages['momoka-danmaku-visibility']('no')
				assert(not Menu:is_open('picture'), 'disabled danmaku retained the old picture menu')
				require_equal(#Elements.curtain.dependents, 0, 'disabled menu retained the curtain')
				menu()
				fixture_messages['momoka-danmaku-visibility']('yes')
				fixture_messages['momoka-danmaku-visibility']('no')
				assert(Menu:is_open('fixture'), 'danmaku disabled an unrelated menu')
			end)
			local function network_file(value, stream, buffering)
				properties['cache-speed'] = value
				properties['demuxer-via-network'] = stream ~= false
				properties['paused-for-cache'] = buffering == true
				Elements.top_bar:observe_network_file()
				return Elements.top_bar
			end
			local function network_render(bar, width, scale, visibility, file_info)
				display.width, display.bx = width or 1280, width or 1280
				state.scale, state.has_playlist = scale or 1, false
				options.top_bar_controls, options.top_bar_title = 'right', 'yes'
				bar.enabled, bar.forced_visibility = true, visibility or 0
				bar.main_title, bar.alt_title = 'Fixture title', file_info or '8.4 GB · 3840×2160 · HEVC · AAC'
				bar:update_render_titles()
				return bar:render()
			end
			test('network speed uses decimal byte units and retains a measured zero', function()
				local bar = network_file(0)
				for _, sample in ipairs({{0, '↓ 0 B/s'}, {999, '↓ 999 B/s'}, {1000, '↓ 1.0 KB/s'},
					{12300000, '↓ 12.3 MB/s'}, {2400000000, '↓ 2.4 GB/s'}}) do
					observers['cache-speed']('cache-speed', sample[1])
					assert(network_render(bar, nil, nil, 1).text:find(sample[2], 1, true), 'missing ' .. sample[2])
				end
			end)
			test('network speed hides unknown invalid and local file readings', function()
				local bar = network_file(12300000)
				for _, value in ipairs({-1, 0/0, math.huge, -math.huge, '123'}) do
					observers['cache-speed']('cache-speed', value)
					assert(not network_render(bar, nil, nil, 1).text:find('↓ ', 1, true), 'invalid reading rendered')
				end
				observers['cache-speed']('cache-speed', nil)
				assert(not network_render(bar, nil, nil, 1).text:find('↓ ', 1, true), 'unknown reading rendered')
				observers['cache-speed']('cache-speed', 12000)
				observers['demuxer-via-network']('demuxer-via-network', false)
				assert(not network_render(bar, nil, nil, 1).text:find('↓ ', 1, true), 'local file claimed network traffic')
			end)
			test('network speed follows chrome and alone appears while buffering', function()
				local bar = network_file(12300000)
				require_equal(network_render(bar, nil, nil, 0), nil)
				observers['paused-for-cache']('paused-for-cache', true)
				local buffering = network_render(bar, nil, nil, 0).text
				assert(buffering:find('↓ 12.3 MB/s', 1, true))
				assert(not buffering:find('Fixture title', 1, true), 'buffering pinned the whole title strip')
				observers['paused-for-cache']('paused-for-cache', false)
				require_equal(network_render(bar, nil, nil, 0), nil)
			end)
			test('file information and network speed have independent recoverable display preferences', function()
				local bar = network_file(12300000)
				local apply = fixture_messages['momoka-player-display']
				apply('no', 'yes')
				local value = network_render(bar, nil, nil, 1).text
				assert(value:find('Fixture title', 1, true) and value:find('↓ 12.3 MB/s', 1, true))
				assert(not value:find('HEVC', 1, true), 'hidden file information rendered')
				apply('yes', 'no')
				value = network_render(bar, nil, nil, 1).text
				assert(value:find('HEVC', 1, true) and not value:find('↓ ', 1, true))
				apply('no', 'no')
				value = network_render(bar, nil, nil, 1).text
				assert(value:find('Fixture title', 1, true) and not value:find('HEVC', 1, true))
				apply('yes', 'yes')
				value = network_render(bar, nil, nil, 1).text
				assert(value:find('HEVC', 1, true) and value:find('↓ 12.3 MB/s', 1, true))
			end)
			test('file boundaries discard network readings and stale property callbacks', function()
				local bar = network_file(12300000)
				local old_speed, old_network = observers['cache-speed'], observers['demuxer-via-network']
				emit('start-file')
				old_speed('cache-speed', 12300000); old_network('demuxer-via-network', true)
				assert(not network_render(bar, nil, nil, 1).text:find('↓ ', 1, true), 'previous file reading returned')
				network_file(0)
				assert(network_render(bar, nil, nil, 1).text:find('↓ 0 B/s', 1, true))
				emit('end-file')
				assert(not network_render(bar, nil, nil, 1).text:find('↓ ', 1, true), 'ended file reading remained')
			end)
			test('network readout aligns under window controls and reserves long file information at all scales', function()
				local bar = network_file(12300000)
				local mt = getmetatable(assdraw.ass_new())
				local original = mt.txt
				local labels
				mt.txt = function(self, x, y, align, value, opts)
					labels[#labels + 1] = {x = x, y = y, align = align, value = value, opts = opts}
					return original(self, x, y, align, value, opts)
				end
				local ok, reason = pcall(function()
					for _, geometry in ipairs({{1280, 1}, {1920, 1.3}, {480, 1}, {480, 1.3}}) do
						labels = {}
						network_render(bar, geometry[1], geometry[2], 0.4, string.rep('Long metadata · ', 40))
						local network, file
						for _, label in ipairs(labels) do
							if label.value == '↓ 12.3 MB/s' then network = label end
							if label.value:find('Long metadata', 1, true) then file = label end
						end
						assert(network and file, 'missing labels at ' .. geometry[1] .. '/' .. geometry[2])
						require_equal(network.align, 6); require_equal(network.y, file.y)
						require_equal(network.opts.opacity, 0.4)
						local left = tonumber(network.opts.clip:match('clip%((%d+)'))
						local _, _, file_right = file.opts.clip:match('clip%((%d+),%s*(%d+),%s*(%d+)')
						assert(tonumber(file_right) <= left - round(8 * state.scale), 'file information overlaps speed')
					end
				end)
				mt.txt = original
				assert(ok, reason)
			end)
			test('movie group has its own title block while movie and episode file information stays below', function()
				local bar = network_file(12300000)
				local mt = getmetatable(assdraw.ass_new())
				local original, labels = mt.txt, {}
				mt.txt = function(self, x, y, align, value, opts)
					labels[#labels + 1] = {x = x, y = y, value = value, opts = opts}
					return original(self, x, y, align, value, opts)
				end
				local ok, reason = pcall(function()
					for _, movie in ipairs({'yes', 'no'}) do
						for _, geometry in ipairs({{1280, 1}, {1920, 1.3}, {480, 1}, {480, 1.3}}) do
							fixture_messages['momoka-player-display']('yes', 'yes', movie)
							fixture_messages['momoka-subline']('HEVC · AAC', 'Fixture group')
							labels = {}
							network_render(bar, geometry[1], geometry[2], 1, string.rep('HEVC · AAC · ', 25))
							local title, file, speed, group
							for _, label in ipairs(labels) do
								if label.value == 'Fixture title' then title = label end
								if label.value:find('HEVC', 1, true) then file = label end
								if label.value:find('↓ ', 1, true) then speed = label end
								if label.value == 'Fixture group' then group = label end
							end
							assert(title and file and speed, 'missing title/file/speed')
							require_equal(file.y, speed.y); assert(file.y > title.y, 'file information did not move below title')
							if movie == 'yes' then
								assert(group, 'movie group block missing')
								local title_bottom = tonumber(title.opts.clip:match(',(%d+)%)$'))
								local _, group_top, _, group_bottom = group.opts.clip:match('clip%((%d+),(%d+),(%d+),(%d+)')
								require_equal(tonumber(group_bottom), title_bottom, 'group block bottom is not aligned with title')
								require_equal(tonumber(group_bottom) - tonumber(group_top), bar.alt_title_size, 'group block did not keep file-info height')
								require_equal(group.y, title_bottom - bar.alt_title_size / 2, 'group label is not centered in its bottom-aligned block')
								assert(group.x > title.x, 'movie group is not after its title')
								local _, _, title_right = title.opts.clip:match('clip%((%d+),(%d+),(%d+)')
								local group_left, _, group_right = group.opts.clip:match('clip%((%d+),(%d+),(%d+)')
								assert(tonumber(title_right) < tonumber(group_left), 'movie title overlaps group')
								assert(tonumber(group_right) <= bar.bx - bar.size * #bar.buttons, 'movie group overlaps window controls')
							else require_equal(group, nil, 'episode unexpectedly split a group block') end
							fixture_messages['momoka-player-display']('no', 'yes', movie)
							local hidden = network_render(bar, geometry[1], geometry[2], 1).text
							assert(not hidden:find('HEVC', 1, true) and not hidden:find('Fixture group', 1, true))
						end
					end
				end)
				mt.txt = original
				assert(ok, reason)
			end)
			test('movie group text is escaped replaced cleared and restored through host messages', function()
				local bar = network_file(12300000)
				fixture_messages['momoka-player-display']('yes', 'yes', 'yes')
				local group = 'Studio {Alpha}\\Name · Unit'
				fixture_messages['momoka-subline']('HEVC · AAC', group)
				require_equal(bar.group_title, ass_escape(group))
				assert(network_render(bar, nil, nil, 1).text:find(ass_escape(group), 1, true), 'escaped group missing')
				fixture_messages['momoka-subline']('HEVC · AAC', 'Replacement group')
				local value = network_render(bar, nil, nil, 1).text
				assert(value:find('Replacement group', 1, true) and not value:find('Alpha', 1, true), 'group replacement retained old text')
				fixture_messages['momoka-player-display']('no', 'yes', 'yes')
				assert(not network_render(bar, nil, nil, 1).text:find('Replacement group', 1, true))
				fixture_messages['momoka-player-display']('yes', 'yes', 'yes')
				assert(network_render(bar, nil, nil, 1).text:find('Replacement group', 1, true), 'display restore lost group')
				for _, missing in ipairs({false, ''}) do
					fixture_messages['momoka-subline']('HEVC · AAC', missing or nil)
					require_equal(bar.group_title, nil, 'missing group retained the previous film group')
					assert(not network_render(bar, nil, nil, 1).text:find('Replacement group', 1, true))
				end
			end)
			test('host subline atomically replaces group across file events and buffering keeps it hidden', function()
				local bar = network_file(12300000)
				fixture_messages['momoka-player-display']('yes', 'yes', 'yes')
				fixture_messages['momoka-subline']('HEVC · AAC', 'Current group')
				observers['paused-for-cache']('paused-for-cache', true)
				local buffering = network_render(bar, nil, nil, 0).text
				assert(buffering:find('↓ ', 1, true) and not buffering:find('Current group', 1, true), 'buffering pinned the group block')
				for _, boundary in ipairs({'start-file', 'end-file'}) do
					fixture_messages['momoka-subline']('HEVC · AAC', 'Previous group')
					emit(boundary)
					fixture_messages['momoka-subline']('Successor information', '')
					require_equal(bar.group_title, nil, 'successor subline retained old group after ' .. boundary)
					assert(not network_render(bar, nil, nil, 1).text:find('Previous group', 1, true))
				end
				fixture_messages['momoka-subline']('HEVC · AAC', 'Loaded group')
				emit('start-file')
				emit('file-loaded')
				assert(network_render(bar, nil, nil, 1).text:find('Loaded group', 1, true), 'loaded event discarded fresh host group')
			end)
			local function panel_state(overrides)
				local value = {context = string.rep('a', 32), serial = 1, open = true, available = true,
					status = '已加载 12 条弹幕', sourceMode = 2,
					sourceModes = {{id = 0, title = '弹弹play'}, {id = 1, title = 'danmu_api'}, {id = 2, title = '两者合并'}},
					sources = {{id = 0, title = '弹弹play'}, {id = 1, title = 'danmu_api'}},
					preferences = {show = true, opacity = 70, fontSize = 36, speed = 1, area = 50, density = 40,
						densityMode = 0, borderStyle = 0, fontFamily = 'Microsoft YaHei', blockedWords = '',
						scaleWithWindow = true, preventOverlap = true, speedSyncPlayback = true,
						scroll = true, top = true, bottom = true, color = true, deduplicate = true},
					defaults = {title = '匿名作品', episode = '1', season = '1', airDate = '2020', tmdb = '', isMovie = false},
					fonts = {'Microsoft YaHei', 'Arial'}, results = {}, resultSource = 1, resultId = '', busy = false}
				for key, item in pairs(overrides or {}) do value[key] = item end
				return value
			end
			local function open_panel(value)
				local panel = require('elements/DanmakuPanel'):new()
				-- No media is opened: the real event establishes the same first-file serial.
				emit('file-loaded')
				panel:set_state(type(value) == 'string' and value or utils.format_json(value or panel_state()))
				assert(Menu:is_open('danmaku'), 'normal state message did not open the video menu')
				return panel, Menu:is_open('danmaku')
			end
			local function activate_panel_row(item, title)
				for index, row in ipairs(item.current.items) do
					if row.title == title then
						item:select_index(index)
						item:activate_selected_item(create_shortcut('enter'), false)
						return
					end
				end
				error('menu row missing: ' .. title)
			end
			local function last_panel_action()
				for index = #commands, 1, -1 do
					local command = commands[index]
					if command[1] == 'script-message' and command[2] == 'momoka-danmaku-panel' then return utils.parse_json(command[3]) end
				end
				error('no panel action reached the host')
			end
			local function title_color(drawn, title)
				local tags = drawn:match('({[^}]+})' .. title)
				return tags and tags:match('\\1c&H(%x%x%x%x%x%x)')
			end
			test('danmaku panel uses chapter menu geometry and real setting rows', function()
				local panel, item = open_panel()
				require_equal(item.item_height, 36)
				require_equal(item.font_size, 17)
				local drawn = item:render().text
				assert(drawn:find('uosc_textures', 1, true), 'standard menu title background missing')
				local danmaku_title = title_color(drawn, '弹幕设置')
				assert(danmaku_title, 'menu title text color missing')
				assert(drawn:find('已加载 12 条弹幕', 1, true), 'status missing on first view')
				for _, id in ipairs({'fontSize', 'opacity', 'speed', 'area'}) do
					require_equal(item:get_menu('momoka-danmaku-' .. id).parent_menu, item.root)
				end
				activate_panel_row(item, '不透明度')
				require_equal(item.current.items[item.current.selected_index].title, '70%')
				activate_panel_row(item, '85%')
				local action = last_panel_action()
				require_equal(action.action, 'set'); require_equal(action.key, 'opacity'); require_equal(action.value, 85)
				require_equal(action.context, string.rep('a', 32))
				item:activate_menu('momoka-danmaku')
				activate_panel_row(item, '显示弹幕')
				assert(not item:get_menu('momoka-danmaku-appearance'), 'disabled display kept dependent appearance controls')
				assert(not item:get_menu('momoka-danmaku-opacity') and not item:get_menu('momoka-danmaku-filters'))
				assert(item:get_menu('momoka-danmaku-source-1'), 'manual search disappeared with display')
				activate_panel_row(item, '显示弹幕')
				assert(item:get_menu('momoka-danmaku-appearance'), 'display recovery did not restore appearance')
				require_equal(item:get_menu('momoka-danmaku-opacity').hint, '85%')
				panel:reset(false)
				local chapters = menu({type = 'chapters', title = '章节', items = {{title = '第一章', value = 1}}})
				local chapter_drawn = chapters:render().text
				assert(chapter_drawn:find('uosc_textures', 1, true), 'chapter title background missing')
				local chapter_title = title_color(chapter_drawn, '章节')
				require_equal(chapter_title, options.menu_background_color, 'chapter title should contrast with its light background')
				require_equal(danmaku_title, chapter_title, 'danmaku title differs from the other standalone menu pages')
			end)
			test('danmaku speed has one checked preset for slider drift and preserves custom steps', function()
				for _, sample in ipairs({{'1.0000000149012', '1×', 16}, {'0.79999999', '0.8×', 16},
					{'1.20000004768', '1.2×', 16}, {'1.25', '1.25×', 17}}) do
					local value = panel_state()
					-- mp.utils.format_json 会缩短小数。按宿主原始精度发给正式解析入口。
					value.preferences.speed = 'raw_speed'
					local json = utils.format_json(value):gsub('"raw_speed"', sample[1])
					local panel, item = open_panel(json)
					require_equal(panel.state.preferences.speed, tonumber(sample[1]))
					local speeds = item:get_menu('momoka-danmaku-speed')
					require_equal(speeds.hint, sample[2])
					require_equal(#speeds.items, sample[3])
					local before = count_command('script-message', 'momoka-danmaku-panel')
					activate_panel_row(item, '滚动速度')
					require_equal(speeds.items[speeds.selected_index].title, sample[2])
					local checked = 0
					for _, speed in ipairs(speeds.items) do if speed.active then checked = checked + 1 end end
					require_equal(checked, 1)
					require_equal(count_command('script-message', 'momoka-danmaku-panel'), before)
					activate_panel_row(item, '1.1×')
					require_equal(last_panel_action().value, 1.1)
					panel:reset(false)
				end
			end)
			test('danmaku quick controls start at the exact current value and step with keys', function()
				local value = panel_state()
				value.preferences.fontSize, value.preferences.opacity = 53, 73
				display.height, display.by = 360, 360
				local panel, item = open_panel(value)
				require_equal(item:get_menu('momoka-danmaku-opacity').hint, '73%')
				activate_panel_row(item, '字号')
				require_equal(item.current.items[item.current.selected_index].title, '53')
				assert(item.current.scroll_y > 0 and item:render().text:find('53', 1, true), 'selected size was not scrolled into view')
				for _, key in ipairs({'down', 'enter'}) do
					item:handle_shortcut(create_shortcut(key), {event = 'press', is_mouse = false})
				end
				require_equal(last_panel_action().value, 54)
				require_equal(item.current.items[item.current.selected_index].title, '54')
				item:handle_shortcut(create_shortcut('left'), {event = 'press', is_mouse = false})
				require_equal(item.current, item.root)
				require_equal(item:get_menu('momoka-danmaku-fontSize').hint, '54')
				panel:reset(false)
			end)
			test('danmaku pointer activates the visible size in a scrolled preview', function()
				local value = panel_state()
				value.preferences.fontSize = 60
				display.height, display.by = 360, 360
				local panel, item = open_panel(value)
				item:select_index(3); item:render()
				local preview = item.layout[2]
				require_equal(preview.menu.id, 'momoka-danmaku-fontSize')
				item:set_scroll_to(2 * item.scroll_step, preview.menu.id)
				cursor.x, cursor.y = preview.x + 40, preview.y + item.padding_y + item.item_height / 2
				item:on_global_mouse_move(); item:update_proximity()
				item:handle_cursor_down(); item:handle_cursor_up()
				require_equal(last_panel_action().value, 24)
				panel:reset(false)
			end)
			test('danmaku panel edits Chinese drafts searches and loads only the host result snapshot', function()
				local value = panel_state()
				local panel, item = open_panel(value)
				activate_panel_row(item, '手动匹配 · danmu_api')
				assert(item:get_menu('momoka-danmaku-source-1-year'), 'danmu_api missing year cell')
				assert(item:get_menu('momoka-danmaku-source-1-month'), 'danmu_api missing month cell')
				assert(item:get_menu('momoka-danmaku-source-1-day'), 'danmu_api missing day cell')
				activate_panel_row(item, '作品名称')
				item:search_query_replace('新片名🙂')
				item:search_submit()
				require_equal(item.current.id, 'momoka-danmaku-source-1')
				activate_panel_row(item, '搜索弹幕')
				local action = last_panel_action()
				require_equal(action.action, 'search'); require_equal(action.title, '新片名🙂'); require_equal(action.source, 1)
				require_equal(action.episode, '1'); require_equal(action.airDate, ''); require_equal(action.tmdb, '')
				-- 首播日期默认留空，点「自动填充」后三格才填入条目日期。
				activate_panel_row(item, '自动填充首播日期')
				activate_panel_row(item, '首播年')
				require_equal(item.current.search.query, '2020')
				item:back()
				activate_panel_row(item, '搜索弹幕')
				action = last_panel_action()
				require_equal(action.airDate, '2020')
				value.open, value.resultId = false, string.rep('b', 32)
				value.results = {{title = '匿名作品 第 1 集', hint = '第 1 季'}, {title = '匿名作品 第 2 集'}}
				panel:set_state(utils.format_json(value))
				require_equal(item.current.id, 'momoka-danmaku-source-1-results')
				require_equal(item.current.items[item.current.selected_index].title, '匿名作品 第 1 集')
				item:handle_shortcut(create_shortcut('enter'), {event = 'press', is_mouse = false})
				action = last_panel_action()
				require_equal(action.action, 'load'); require_equal(action.resultId, value.resultId); require_equal(action.index, 1)
				require_equal(action.episodeId, nil); require_equal(action.source, nil)
				panel:reset(false)
			end)
			test('danmaku search ignores old snapshots, supports retry and leaves other menus alone', function()
				local value = panel_state({resultId = string.rep('a', 32), results = {{title = '上次结果'}}})
				local panel, item = open_panel(value)
				activate_panel_row(item, '手动匹配 · danmu_api')
				activate_panel_row(item, '搜索弹幕')
				value.open = false
				panel:set_state(utils.format_json(value))
				require_equal(item.current.id, 'momoka-danmaku-source-1')
				value.busy, value.resultId, value.results = true, string.rep('b', 32), {}
				panel:set_state(utils.format_json(value))
				local before = count_command('script-message', 'momoka-danmaku-panel')
				activate_panel_row(item, '正在处理…')
				require_equal(count_command('script-message', 'momoka-danmaku-panel'), before)
				value.busy, value.status = false, '搜索弹幕失败，请稍后重试。'
				panel:set_state(utils.format_json(value))
				assert(not item:get_menu('momoka-danmaku-source-1-results'))
				assert(item:render().text:find('搜索弹幕失败', 1, true))
				activate_panel_row(item, '搜索弹幕')
				value.busy, value.resultId = true, string.rep('c', 32)
				panel:set_state(utils.format_json(value))
				value.busy, value.results = false, {{title = '重试成功'}}
				panel:set_state(utils.format_json(value))
				require_equal(item.current.id, 'momoka-danmaku-source-1-results')
				item:back(); activate_panel_row(item, '搜索弹幕'); item:back()
				activate_panel_row(item, '不透明度')
				value.resultId = string.rep('d', 32)
				panel:set_state(utils.format_json(value))
				require_equal(item.current.id, 'momoka-danmaku-opacity')
				panel:reset(false)
			end)
			test('danmaku unavailable sources and date autofill disappear and recover', function()
				local value = panel_state({sources = {}, sourceModes = {}})
				local panel, item = open_panel(value)
				assert(not item:get_menu('momoka-danmaku-source-1') and not item:get_menu('momoka-danmaku-sourceMode'))
				value = panel_state({open = false})
				value.defaults.airDate = ''
				panel:set_state(utils.format_json(value))
				activate_panel_row(item, '手动匹配 · danmu_api')
				for _, row in ipairs(item.current.items) do assert(row.title ~= '自动填充首播日期') end
				value.defaults.airDate = '2021-11-08'
				panel:set_state(utils.format_json(value))
				activate_panel_row(item, '自动填充首播日期')
				activate_panel_row(item, '搜索弹幕')
				require_equal(last_panel_action().airDate, '2021-11-08')
				panel:reset(false)
			end)
			test('danmaku panel movie controls and conditional overlap stay consistent', function()
				local value = panel_state()
				value.defaults.isMovie, value.preferences.densityMode = true, 2
				local panel, item = open_panel(value)
				assert(not item:get_menu('momoka-danmaku-source-1-episode'))
				assert(not item:get_menu('momoka-danmaku-source-1-season'))
				for _, row in ipairs(item:get_menu('momoka-danmaku-appearance').items) do
					assert(row.title ~= '智能防挡弹幕', 'overlap mode kept ineffective overlap switch')
				end
				panel:reset(false)
			end)
			test('danmaku panel close and file boundaries release keys and reject late states', function()
				local value = panel_state()
				local panel, item = open_panel(value)
				activate_panel_row(item, '关闭')
				require_equal(last_panel_action().action, 'close')
				require_equal(Menu:is_open('danmaku'), nil)
				panel:set_state(utils.format_json(value))
				require_equal(Menu:is_open('danmaku'), nil)
				value.context = string.rep('c', 32)
				panel:set_state(utils.format_json(value))
				assert(Menu:is_open('danmaku'))
				emit('start-file')
				require_equal(Menu:is_open('danmaku'), nil)
				value.context = string.rep('d', 32)
				panel:set_state(utils.format_json(value))
				require_equal(Menu:is_open('danmaku'), nil)
				require_equal(properties['input-ime'], false)
			end)
			test('danmaku panel updates cannot take over an unrelated menu', function()
				local value = panel_state()
				local panel = open_panel(value)
				local other = menu({type = 'chapters', title = '章节', items = {{title = '第一章', value = 1}}})
				value.open = false
				panel:set_state(utils.format_json(value))
				require_equal(Menu:is_open(), other)
			end)
			test('danmaku panel preserves IME and invalid TMDB never falls back to title search', function()
				for _, original in ipairs({false, true}) do
					properties['input-ime'] = original
					local panel, item = open_panel()
					require_equal(properties['input-ime'], original)
					activate_panel_row(item, '手动匹配 · 弹弹play')
					activate_panel_row(item, '作品名称')
					require_equal(properties['input-ime'], true)
					item:search_query_replace('匿名中文草稿')
					item:search_submit()
					require_equal(properties['input-ime'], original)
					activate_panel_row(item, '匹配方式')
					activate_panel_row(item, 'TMDB ID 匹配')
					item:activate_menu('momoka-danmaku-source-0')
					local before = count_command('script-message', 'momoka-danmaku-panel')
					activate_panel_row(item, '搜索弹幕')
					require_equal(count_command('script-message', 'momoka-danmaku-panel'), before)
					activate_panel_row(item, 'TMDB ID')
					item:search_query_replace('209867'); item:search_submit()
					activate_panel_row(item, '搜索弹幕')
					local action = last_panel_action()
					require_equal(action.matchMode, 'tmdb'); require_equal(action.tmdb, '209867')
					panel:reset(true)
					require_equal(properties['input-ime'], original)
				end
			end)
			test('danmaku editors left-align the value and draw no search glyph', function()
				-- 2026-12-08 用户报「搜索和数字的位置反了」：编辑集数/季数/日期时不该出现放大镜，
				-- 值也不能贴到框右沿。改动在 Menu.lua 的 MOMOKA[danmaku-editor] 与 editor 的两个字段。
				local panel, item = open_panel()
				activate_panel_row(item, '手动匹配 · danmu_api')
				activate_panel_row(item, '集数')
				local editor = item.current
				require_equal(editor.search_icon, false, 'editor kept the search icon')
				require_equal(editor.search_align, 'left', 'editor value is not left aligned')
				item:search_query_replace('731')
				local function value_x(ass_text)
					for tags in ass_text:gmatch('({[^}]*})731') do
						local x = tags:match('\\pos%((%d+)')
						if x then return tonumber(x) end
					end
				end
				local text = item:render().text
				local left = value_x(text)
				editor.search_align = 'right'
				local right = value_x(item:render().text)
				assert(left and right, 'editor value was not drawn')
				local width = editor.width or 300
				assert(left < right - width / 3, 'value did not move to the left edge: ' .. left .. ' / ' .. right)
				panel:reset(false)
			end)
			test('danmaku panel draft edits cancel pending search and retire old results', function()
				local value = panel_state({busy = true, resultId = string.rep('b', 32),
					results = {{title = '旧作品', hint = '旧结果'}}})
				local panel, item = open_panel(value)
				activate_panel_row(item, '手动匹配 · danmu_api'); activate_panel_row(item, '作品名称')
				item:search_query_replace('新作品'); item:search_submit()
				require_equal(last_panel_action().action, 'cancelSearch')
				require_equal(last_panel_action().source, 1)
				value.open, value.busy = false, false
				panel:set_state(utils.format_json(value))
				assert(not item:get_menu('momoka-danmaku-source-1-results'), 'late result revived after changing the search draft')
				activate_panel_row(item, '搜索弹幕')
				require_equal(last_panel_action().title, '新作品')
				panel:reset(false)
			end)
			test('danmaku panel hides unavailable source modes and keeps long status readable', function()
				local value = panel_state({sourceModes = {{id = 0, title = '弹弹play'}, {id = 2, title = '两者合并'}},
					status = 'danmu_api · 已加载 2488 条弹幕 · ' .. string.rep('匿名作品与弹幕状态', 35) .. '末尾'})
				display.width, display.bx = 360, 360
				local panel, item = open_panel(value)
				require_equal(#item:get_menu('momoka-danmaku-sourceMode').items, 2)
				local status = item:get_menu('momoka-danmaku-status')
				assert(status.title:find('2488', 1, true) and status.title:find('…', 1, true), 'missing count or truncation indicator')
				activate_panel_row(item, status.title)
				local lines = {}
				for _, line in ipairs(item.current.items) do
					assert(line.title_width <= item.current.width - item.item_indent - item.item_pad_right, 'clipped status line')
					lines[#lines + 1] = line.title
				end
				require_equal(table.concat(lines), value.status)
				item:handle_shortcut(create_shortcut('end'), {event = 'press', is_mouse = false})
				state.render_last_time = mp.get_time() + 0.2
				assert(item.current.selected_index == #item.current.items and item:render().text:find('尾', 1, true), 'status tail not reachable by keyboard')
				panel:reset(false)
			end)
			test('subline draws in a real italic family, with a synthetic-italic prefix', function()
				local bar = network_file(nil, false)
				canvas()
				local ass = network_render(bar, 1280, 1, 1, '987.4 MB · 1080p · H264 · EAC3 · MWeb')
				assert(ass.text:find('\\fnArial', 1, true), 'subline did not switch to Arial')
				assert(ass.text:find('\\i1', 1, true), 'subline lost its italic flag')
				-- 前缀「└」单独切到没有斜体字面的雅黑，让 libass 自行合成倾斜（用户 2026-11-30「让└和旁边的
				-- 字体看上去一样斜」）：Arial 的斜体字面把框线 U+2514 按正体设计，只剩它一个不斜。画完前缀
				-- 必须切回 Arial，正文那一段不能跟着变成雅黑。
				assert(ass.text:find('{\\fnMicrosoft YaHei UI}└{\\fnArial}', 1, true),
					'prefix did not switch to the synthetic-italic family')
				-- 量宽必须按同一支字体分档：同在 17px 斜体下，Arial 与更宽的 Verdana 不能是同一个数。
				local sample = '└ 987.4 MB · 1080p · H264 · EAC3 · MWeb'
				local width_arial = text_width(sample, {size = 17, italic = true, font = 'Arial'})
				local width_verdana = text_width(sample, {size = 17, italic = true, font = 'Verdana'})
				assert(width_arial > 0, 'text measurement returned nothing')
				assert(math.abs(width_arial - width_verdana) > 1, 'width cache ignored opts.font')
			end)
			test('fallback screenshot uses the host file-scoped shortcut', function()
				local function find(items)
					for _, item in ipairs(items) do
						if item.title == '截图' then return item.value end
						if item.items then local value = find(item.items); if value then return value end end
					end
				end
				require_equal(find(create_default_menu_items()), 'script-message momoka-shortcut screenshot')
			end)
			test('external track reload advertises a registered F5 key', function()
				properties['track-list'] = {{type = 'sub', id = 1, external = true, title = 'fixture.srt'}}
				local open = create_select_tracklist_type_menu_opener({type = 'sub', prop = 'sid', title = 'Subtitles'})
				open()
				assert(keys.f5, 'F5 has no input binding')
				keys.f5.callback({event = 'press', is_mouse = false})
				require_equal(count_command('sub-reload'), 1)
			end)
		end)
		if not ok then results[#results + 1] = {name = 'fixture setup', passed = false, detail = tostring(fatal)} end
		for key, value in pairs(native_mp) do mp[key] = value end
		request_render, tween = original_request_render, original_tween
		native_mp.commandv('script-message', 'fixture-result', utils.format_json(results))
	end)
end
