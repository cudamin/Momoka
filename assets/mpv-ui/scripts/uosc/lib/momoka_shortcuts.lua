-- Momoka 新增（2026-10-08），2026-10-25、2026-10-26、2026-11-10、2026-11-21、2026-11-27、2026-11-29 修改。本文件属于修改后的 uosc，按 LGPL-2.1 提供。
-- MOMOKA[shortcuts] 2026-10-08: the host owns action identities; modal menus temporarily own their keys.
local bindings = {}
local active = {}
local skip_pressed = {}
local seek_pressed

local function release_seek()
	if not seek_pressed then return end
	momoka_notify('momoka-seek-key-up', seek_pressed.action)
	seek_pressed = nil
end

-- Match the host's canonical key spelling. A punctuation key is one key, never command text.
local named_keys = {
	SPACE = true, SHARP = true, BS = true, DEL = true, INS = true, HOME = true, END = true,
	ESC = true, ENTER = true, TAB = true, CAPS_LOCK = true, NUM_LOCK = true, SCROLL_LOCK = true,
	PRINT = true, PAUSE = true, MENU = true, SLEEP = true,
	MUTE = true, GO_BACK = true, GO_FORWARD = true, SEARCH = true, FAVORITES = true,
	HOMEPAGE = true, MAIL = true, PLAYONLY = true, PAUSEONLY = true,
	PGUP = true, PGDWN = true, LEFT = true, RIGHT = true, UP = true, DOWN = true,
	KP_DEC = true, KP_SEPARATOR = true, KP_DIVIDE = true, KP_MULTIPLY = true, KP_SUBTRACT = true, KP_ADD = true,
	KP_ENTER = true, KP_BEGIN = true, KP_PGUP = true, KP_PGDWN = true, KP_HOME = true, KP_END = true,
	KP_LEFT = true, KP_RIGHT = true, KP_UP = true, KP_DOWN = true, KP_INS = true, KP_DEL = true,
	VOLUME_MUTE = true, VOLUME_DOWN = true, VOLUME_UP = true, NEXT = true, PREV = true,
	STOP = true, PLAYPAUSE = true, RECORD = true, FORWARD = true, REWIND = true,
	CHANNEL_UP = true, CHANNEL_DOWN = true, ZOOMIN = true, XF86_BACK = true, XF86_FORWARD = true, XF86_REFRESH = true,
	XF86_STOP = true, XF86_SEARCH = true, XF86_FAVORITES = true, XF86_HOMEPAGE = true,
}
local punctuation_keys = {['['] = true, [']'] = true, ['-'] = true, ['='] = true,
	[','] = true, ['.'] = true, ['`'] = true}
-- WM_APPCOMMAND names from mpv 270367e8af, osdep/w32_keyboard.c (appcmd_map).
local media_keys = {
	NEXT = true, PREV = true, STOP = true, PLAYPAUSE = true, PLAYONLY = true, PAUSEONLY = true,
	RECORD = true, FORWARD = true, REWIND = true, CHANNEL_UP = true, CHANNEL_DOWN = true,
	MUTE = true, VOLUME_DOWN = true, VOLUME_UP = true, HOMEPAGE = true, MAIL = true,
	FAVORITES = true, SEARCH = true, GO_BACK = true, GO_FORWARD = true,
}
local media_fallback_section = 'momoka-media-fallback'
local captures_media_keys = false

-- mpv enables WM_APPCOMMAND for all supported keys at once. Keep its stock commands
-- underneath the configured bindings from this script, including when a menu owns input.
local function enable_media_fallback()
	local commands = {}
	for key in pairs(media_keys) do
		for _, prefix in ipairs({'', 'Shift+', 'Alt+', 'Alt+Shift+', 'Ctrl+', 'Ctrl+Shift+', 'Ctrl+Alt+', 'Ctrl+Alt+Shift+'}) do
			commands[#commands + 1] = prefix .. key .. ' ignore'
		end
	end
	mp.input_define_section(media_fallback_section, table.concat(commands, '\n'), 'force')
	mp.input_enable_section(media_fallback_section)
end

local function valid_key(key)
	if #key >= 48 then return false end
	local bare = key
	for _, modifier in ipairs({'Ctrl+', 'Alt+', 'Shift+'}) do
		if bare:sub(1, #modifier) == modifier then bare = bare:sub(#modifier + 1) end
	end
	if named_keys[bare] or punctuation_keys[bare] or bare:match('^[a-z0-9]$') or bare:match('^[!-~]$')
		or bare:match('^KP[0-9]$') then return true end
	local hex = bare:match('^0x([a-fA-F0-9]+)$')
	if hex and #hex <= 6 then
		local code = tonumber(hex, 16)
		return code >= 0xA0 and code <= 0x10FFFF
			and not (code >= 0xD800 and code <= 0xDFFF)
			and not (code >= 0xFDD0 and code <= 0xFDEF) and code % 0x10000 < 0xFFFE
	end
	local number = bare:match('^F(%d+)$')
	return number ~= nil and tonumber(number) >= 1 and tonumber(number) <= 24
end

function momoka_clear_shortcuts(preserve_pressed)
	for _, name in ipairs(active) do mp.remove_key_binding(name) end
	active = {}
	if not preserve_pressed then
		skip_pressed = {}
		release_seek()
	end
end

function momoka_refresh_shortcuts()
	momoka_clear_shortcuts(true)
	if Menu:is_open() or Elements:v('danmaku_input', 'focused', false) then
		skip_pressed = {}
		release_seek()
		return
	end
	if seek_pressed and bindings[seek_pressed.key] ~= seek_pressed.action then release_seek() end
	for key, action in pairs(bindings) do
		-- mpv can retain the old binding name until release; never reuse it for another key.
		local name = 'momoka-action-' .. key:gsub('.', function(char) return string.format('%02x', char:byte()) end)
		active[#active + 1] = name
		local short_seek = action == 'seek-forward' or action == 'seek-backward'
		local repeatable = (not short_seek and action:find('seek-', 1, true) == 1) or action:find('volume-', 1, true) == 1
			or action:find('subtitle-seek-', 1, true) == 1 or action:find('subtitle-scale-', 1, true) == 1
			or action:find('subtitle-position-', 1, true) == 1
			or action == 'video-zoom-in' or action == 'video-zoom-out'
			or (action:find('video-pan-', 1, true) == 1 and action ~= 'video-pan-reset')
		mp.add_forced_key_binding(key, name, function(info)
			local event = info and info.event or 'press'
			if event == 'up' then
				-- Replacing a binding may cancel its old down; only the real release ends this press.
				if not info.canceled then skip_pressed[key] = nil end
				if seek_pressed and seek_pressed.key == key then release_seek() end
				return
			end
			if event == 'repeat' and (skip_pressed[key] or not repeatable) then return end
			if event == 'down' or event == 'press' then skip_pressed[key] = nil end
			-- The prompt can disappear before release and restore a repeating seek/volume action.
			if action == 'take-skip' or action == 'dismiss-skip' then skip_pressed[key] = true end
			if short_seek and event == 'down' then
				release_seek()
				seek_pressed = {key = key, action = action}
				momoka_notify('momoka-seek-key-down', action)
			elseif action ~= '' then
				momoka_notify('momoka-shortcut', action)
			end
		end, {complex = true, repeatable = repeatable})
	end
end

local function reset_pressed()
	skip_pressed = {}
	release_seek()
end

mp.register_event('start-file', reset_pressed)
mp.register_event('end-file', reset_pressed)

mp.register_script_message('momoka-shortcuts', function(json)
	local values = utils.parse_json(json)
	if type(values) ~= 'table' then return end
	local next_bindings = {}
	local receives_media_keys = false
	for key, action in pairs(values) do
		if type(key) == 'string' and type(action) == 'string'
			and valid_key(key)
			and (action == '' or action:match('^[a-z][a-z0-9%-]*$')) then
			next_bindings[key] = action
			if action ~= '' and media_keys[key:match('([^+]+)$')] then receives_media_keys = true end
		end
	end
	if receives_media_keys and not captures_media_keys then
		enable_media_fallback()
	elseif captures_media_keys and not receives_media_keys then
		mp.set_property_bool('input-media-keys', false)
		mp.input_disable_section(media_fallback_section)
	end
	bindings = next_bindings
	momoka_refresh_shortcuts()
	if receives_media_keys then
		mp.flush_keybindings()
		mp.set_property_bool('input-media-keys', true)
	end
	captures_media_keys = receives_media_keys
end)
