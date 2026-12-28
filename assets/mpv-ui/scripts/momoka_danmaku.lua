-- Momoka's independent danmaku layer. No HTTP, media reads, credentials or subtitle tracks.
-- Every transfer is bound to this script's file serial and a host load id; stale chunks are discarded.
local mp = require('mp')
local utils = require('mp.utils')
local overlay = mp.create_osd_overlay('ass-events')
overlay.z = -10 -- uosc/normal OSD stays above comments.
local serial, loaded, transfer = 0, false, nil
local highest_transfer = 0
local comments, layout = {}, {}
local default_opacity = 80
local default_font_family = 'Microsoft YaHei Semibold'
local default_border_style = 1 -- Heavy ink, also the Bilibili desktop player's default.
-- Approximated with one ASS event per comment. See Bilibili npd.491.8e830665.js getShadow.
-- These are physical pixels so resizing the OSD canvas does not thicken the edge.
local border_styles = {
    [0] = {border = 0.35, blur = 0.55, shadow = 0},
    [1] = {border = 0.90, blur = 0.55, shadow = 0},
    [2] = {border = 0.15, blur = 0.65, shadow = 1}
}
local text_padding = 11 -- Reserve the same width for all three soft edges.
local options = {show = false, opacity = default_opacity, fontSize = 36, speed = 1, area = 50, density = 40, delay = 0,
    scaleWithWindow = true, avoidSubtitles = false, preventOverlap = true, speedSyncPlayback = true,
    fontFamily = default_font_family, bold = false, borderStyle = default_border_style, densityMode = 0}
local host_window_big, host_monitor_height, host_window_revision = false, nil, 0
local native_monitor_height
local width, height, physical_width = 1280, 720, 1280
local physical_height, planned_font, planned_area = 720, 36, 360
local speed_segments, playback_speed = {}, 1
local media_clock
local has_scrolling, display_cadence, cadence_suppressed = false, nil, false
local display_fps, measured_fps, cadence_sample, cadence_next_check
local maximum_duration = 16
local timer, resize_timer, pending_resize
local frame_interval, frame_deadline = 1 / 60, nil
local resize_quiet_seconds, resize_max_seconds = 0.15, 0.5
local render
local draw_pending, draw_busy, draw_failed, shutting_down
local submit_draw

-- Native overlay:update is synchronous. One bounded asynchronous request lets the
-- animation clock keep its cadence; while busy retain only the latest draw/removal.
submit_draw = function(retry)
    if shutting_down or draw_busy or not draw_pending then return end
    local request = draw_pending
    draw_pending, draw_busy = nil, true
    mp.command_native_async(request, function(success, _, failure)
        draw_busy = false
        if not success and not draw_failed then mp.msg.warn('Danmaku overlay rejected: ' .. tostring(failure)) end
        draw_failed = not success
        if not success and request.format == 'none' and not draw_pending and not retry and not shutting_down then
            -- Clear stops the timer, so a transient removal failure has no later frame
            -- to repair it. Retry once; a queued successor always takes precedence.
            draw_pending = request
            submit_draw(true)
            return
        end
        submit_draw()
    end)
end

local function draw_overlay(remove)
    if shutting_down then return end
    draw_pending = {name = 'osd-overlay', id = overlay.id, format = remove and 'none' or 'ass-events',
        data = remove and '' or overlay.data, res_x = overlay.res_x or 0, res_y = overlay.res_y or 0, z = overlay.z}
    submit_draw()
end

local function finite(value)
    return type(value) == 'number' and value == value and value ~= math.huge and value ~= -math.huge
end

local function clamp(value, low, high, fallback)
    return finite(value) and math.max(low, math.min(high, value)) or fallback
end

local function escape(text)
    -- Same libass-safe escaping as bundled uosc: literal backslashes cannot become ASS directives.
    return text:gsub('\\', '\\\239\187\191'):gsub('{', '\\{'):gsub('}', '\\}'):gsub('[\r\n]', ' ')
end

local function font_family(value)
    if type(value) ~= 'string' or #value > 256 or value:find('[\\{}%c]') then return default_font_family end
    local trimmed = value:match('^%s*(.-)%s*$')
    return trimmed ~= '' and trimmed or default_font_family
end

local function font_size(canvas_height)
    local current_height = canvas_height or physical_height
    if not options.scaleWithWindow then return options.fontSize * 720 / current_height end
    local monitor_height = host_monitor_height or native_monitor_height or 1440
    -- The default setting of 36 renders as 33 physical pixels at 1440p.
    local physical_font = options.fontSize * (33 / 36) * (monitor_height / 1440)
    if current_height < 314 and not host_window_big and not mp.get_property_native('fullscreen', false)
        and not mp.get_property_native('window-maximized', false) then
        physical_font = physical_font * math.max(16 / 27, current_height / 314)
    end
    return physical_font * 720 / current_height
end

local function font_extent(font)
    -- Emoji and fallback fonts can be taller than fs; leave room for their ink and bold strokes.
    -- Each lane is also clipped below so an exceptional font cannot draw into its neighbor.
    return font * 1.4 + 3
end

local function subtitle_visible()
    -- mpv 270367e8af command.c: sid GET returns the actual selected user_tid, or -2/no;
    -- options.c: visibility is independent. Do not use sub-text: bitmap tracks need this margin too.
    for _, prefix in ipairs({'', 'secondary-'}) do
        local id = tonumber(mp.get_property_native(prefix .. 'sid', 'no'))
        if id and id > 0 and mp.get_property_native(prefix .. 'sub-visibility', false) == true then return true end
    end
    return false
end

local function display_area()
    return 720 * math.min(options.area, options.avoidSubtitles and subtitle_visible() and 80 or 100) / 100
end

local function current_speed()
    return clamp(mp.get_property_number('speed', 1), 0.01, 100, 1)
end

local duration_bands = {
    {boundary = 558, maximum = 13, minimum = 7},
    {boundary = 888, maximum = 14, minimum = 8},
    {boundary = 1082, maximum = 14, minimum = 9},
    {boundary = 1246, maximum = 15, minimum = 10},
    {boundary = 1452, maximum = 16, minimum = 11},
    {boundary = 1744, maximum = 18, minimum = 13},
    {boundary = 2314, maximum = 20, minimum = 14},
    {boundary = 2560, maximum = 22, minimum = 16}
}

local function bilibili_duration(container_width, comment_width)
    -- Bilibili's tz duration curve; both inputs must use the same viewport pixel coordinates.
    if not finite(container_width) or not finite(comment_width) or container_width <= 0 or comment_width <= 0
        or container_width < duration_bands[1].boundary then return 4.5 end
    local maximum, minimum
    if container_width > duration_bands[#duration_bands].boundary then
        local extra = math.floor((container_width - duration_bands[#duration_bands].boundary) / 500)
        maximum, minimum = 22 + extra, 16 + extra
    else
        for index = 2, #duration_bands do
            if container_width <= duration_bands[index].boundary then
                maximum, minimum = duration_bands[index - 1].maximum, duration_bands[index - 1].minimum
                break
            end
        end
    end
    if not maximum or not minimum then return 4.5 end
    local curve = math.log((maximum - minimum) / 0.1 - 1) / 0.2 + 0.2
    local duration = minimum + (maximum - minimum) /
        (1 + math.exp(-0.2 * (comment_width / container_width - curve)))
    return finite(duration) and duration or 4.5
end

local function advancing()
    return not mp.get_property_native('pause', false)
        and not mp.get_property_native('paused-for-cache', false)
        and not mp.get_property_native('core-idle', false)
end

local function cadence_flag(name)
    -- mpv_set_property_string stores user-data flags as strings; Lua's 'no' is truthy.
    local value = mp.get_property_native('user-data/momoka-danmaku-cadence-' .. name, false)
    return value == true or value == 'yes' or value == 'true' or value == 1 or value == '1'
end

local function same_rate(a, b)
    return finite(a) and finite(b) and math.abs(a - b) < 0.001
end

local function restore_present_rate(owned)
    if not owned or not owned.divisor then return end
    -- The host may already have applied a new profile or the next file's options.
    if mp.get_property_number('d3d11-sync-interval') == owned.divisor then
        mp.set_property_native('d3d11-sync-interval', 1)
    end
    if same_rate(mp.get_property_number('display-fps-override'), owned.rate) then
        mp.set_property_native('display-fps-override', owned.refresh)
    end
end

local function keep_display_cadence(source_rate)
    local owned = display_cadence
    -- The film is on time and presents still outpace it. Keep the working clock
    -- under desktop load, including after division when pre-switch samples linger.
    if owned.divisor then return measured_fps <= owned.refresh end
    if measured_fps >= display_fps then return false end
    if mp.get_property('d3d11-output-mode') ~= 'composition' then return display_fps >= 100 end
    if display_fps < 100 then return true end
    -- DXGI Present waits whole refresh intervals. Match mpv's repeat clock to
    -- that interval, aiming near 60 Hz with headroom for decoding and composition.
    local refresh = mp.get_property_number('display-fps-override')
    if not same_rate(refresh, display_fps)
        or mp.get_property_number('d3d11-sync-interval') ~= 1 then return false end
    local divisor = math.min(4, math.floor(refresh / 60 + 0.5))
    if divisor < 2 or refresh / divisor < 50 or refresh / divisor <= source_rate then return true end
    owned.refresh, owned.divisor, owned.rate = refresh, divisor, refresh / divisor
    -- A failed second write goes through release_display_cadence and undoes the first.
    return mp.set_property_native('d3d11-sync-interval', divisor)
        and mp.set_property_native('display-fps-override', owned.rate)
end

local function try_full_refresh(owned)
    -- Spend one attempt per proven full-rate run. A consistently overloaded
    -- window must not oscillate between full and reduced refresh.
    owned.proven_refresh = nil
    if not same_rate(mp.get_property_number('display-fps-override'), owned.rate)
        or mp.get_property_number('d3d11-sync-interval') ~= owned.divisor
        or mp.get_property('d3d11-output-mode') ~= 'composition'
        or mp.get_property('video-sync') ~= owned.applied or cadence_flag('blocked') then return end
    -- Raise the clock first while the divisor still caps presentation. If
    -- restoring full-rate presents fails, roll the clock back before returning.
    if not mp.set_property_native('display-fps-override', owned.refresh) then return end
    if not mp.set_property_native('d3d11-sync-interval', 1) then
        mp.set_property_native('display-fps-override', owned.rate)
        return
    end
    owned.recovering = owned.refresh
    owned.refresh, owned.divisor, owned.rate = nil, nil, nil
end

local function needs_stable_sample(owned)
    if owned.divisor then
        return same_rate(owned.proven_refresh, owned.refresh) and same_rate(display_fps, owned.rate)
    end
    return display_fps >= 100 and not same_rate(display_fps, owned.proven_refresh)
end

local function release_display_cadence()
    -- The host is committing a user timing choice. Keep restoration ownership
    -- until its success/failure is known, even if clear stops the drawing timer.
    if cadence_flag('pending') then return end
    local owned = display_cadence
    display_cadence, cadence_sample, cadence_next_check = nil, nil, nil
    restore_present_rate(owned)
    if owned and not cadence_flag('blocked')
        and mp.get_property('video-sync') == owned.applied then
        mp.set_property('video-sync', owned.original)
    end
    if owned then mp.set_property_native('user-data/momoka-danmaku-cadence-active', false) end
end

local function check_display_cadence()
    local owned = display_cadence
    if not owned or cadence_flag('pending') or not advancing() then cadence_sample = nil; return end
    -- A stale/remote Present clock can report 60 Hz but actually wait hundreds of ms.
    -- Do not let a temporary OSD policy slow the film down in that environment.
    local now = mp.get_time()
    if not cadence_next_check or now >= cadence_next_check then
        -- estimated-display-fps does not reliably send change notifications on every VO.
        display_fps = mp.get_property_number('display-fps')
        measured_fps = mp.get_property_number('estimated-display-fps')
        -- A speed change can exhaust the divided target even when the
        -- estimator agrees with it. Use the existing one-second guard.
        if owned.divisor then
            local source = mp.get_property_number('container-fps')
            owned.no_headroom = finite(source) and source * current_speed() >= owned.rate
        end
        cadence_next_check = now + 0.5
    end
    local error_ratio = finite(display_fps) and finite(measured_fps) and display_fps >= 24
        and measured_fps > 0 and math.abs(measured_fps - display_fps) / display_fps
    local mismatch = (owned.divisor and owned.no_headroom) or (error_ratio and error_ratio > 0.25)
    local recovering = owned.recovering and same_rate(display_fps, owned.recovering)
    if recovering and error_ratio and not mismatch then owned.recovering = nil end
    if not mismatch and not (error_ratio and error_ratio <= 0.1 and needs_stable_sample(owned)) then
        cadence_sample = nil
        return
    end
    local previous = cadence_sample
    if previous and (previous.mismatch ~= mismatch or (not mismatch and not same_rate(previous.fps, display_fps))) then
        previous = nil
    end
    if previous and now - previous.at < 1 then return end
    -- A busy high-refresh display can still repeat video frames smoothly. Check
    -- real media progress, never the interpolated animation position, once per window.
    local position = mp.get_property_number('time-pos')
    cadence_sample = {at = now, position = position, mismatch = mismatch, fps = display_fps,
        measured = measured_fps, since = previous and previous.since or now}
    if not previous then return end
    local speed = current_speed()
    local source = mp.get_property_number('container-fps')
    local expected = (now - previous.at) * speed
    local healthy = finite(measured_fps) and measured_fps >= 24
        and finite(source) and source > 0 and measured_fps > source * speed
        and (not owned.divisor or owned.rate > source * speed)
        and mp.get_property_native('display-sync-active', false)
        and finite(position) and finite(previous.position)
        and math.abs(position - previous.position - expected) <= expected * 0.2
    if not mismatch then
        if not healthy then cadence_sample = nil; return end
        if now - previous.since >= 5 then
            if owned.divisor then try_full_refresh(owned) else owned.proven_refresh = display_fps end
            cadence_sample = nil
        end
        return
    end
    -- mpv's rolling estimate still includes divided presents for several seconds.
    -- A healthy, rising estimate after our own switch is not another overload.
    if healthy and recovering and same_rate(previous.fps, display_fps) and measured_fps < display_fps
        and measured_fps > previous.measured * 1.02 and now - previous.since < 12 then return end
    owned.recovering = nil
    if healthy and keep_display_cadence(source * speed) then return end
    cadence_suppressed = true
    release_display_cadence()
    mp.msg.warn('Danmaku display cadence unavailable; restored the original video clock')
end

local function sync_display_cadence()
    if cadence_flag('pending') then return end
    local mode = mp.get_property('video-sync', 'audio')
    if display_cadence and mode ~= display_cadence.applied then
        -- A menu, profile or another owner changed timing. Keep that choice for this file.
        cadence_suppressed = true
        release_display_cadence()
    end
    local wanted = loaded and options.show and has_scrolling
        and not options.preserveVideoSync
        and not cadence_flag('blocked')
        and not mp.get_property_native('interpolation', false)
    if wanted then
        for _, filter in ipairs(mp.get_property_native('vf', {})) do
            if filter.name == 'vapoursynth' or filter.label == 'svp' then wanted = false; break end
        end
    end
    if not wanted then release_display_cadence(); return end
    if display_cadence or cadence_suppressed or mode ~= 'audio' then return end
    -- mpv 270367e8af playloop.c handle_osd_redraw defers ordinary playback OSD
    -- to video frames. Display-sync repeats redraw the OSD at display cadence.
    -- vdrop retains the audio clock, including passthrough; do not enable interpolation
    -- or override an existing display-sync / SVP policy. This is temporary, not a preference.
    local applied = 'display-vdrop'
    if mp.set_property('video-sync', applied) and mp.get_property('video-sync') == applied then
        display_cadence = {original = mode, applied = applied}
        mp.set_property_native('user-data/momoka-danmaku-cadence-active', true)
    end
end

local function media_position()
    local sampled = mp.get_property_number('time-pos')
    if not finite(sampled) then media_clock = nil; return nil end
    local now, running, rate = mp.get_time(), advancing(), current_speed()
    local clock = media_clock
    local elapsed = clock and math.max(0, now - clock.at) or 0
    -- time-pos is a discrete media sample, not a display animation clock. Interpolate
    -- between samples; only a discontinuity may move an existing comment backwards.
    if not clock or now < clock.at
        or math.abs(sampled - clock.sampled) > math.max(0.25, elapsed * clock.rate + 0.125) then
        media_clock = {sampled = sampled, position = sampled, at = now, rate = rate, running = running}
        return sampled
    end
    local step = clock.running and elapsed * clock.rate or 0
    local position = clock.position + step
    if not running and sampled ~= clock.sampled then
        -- Frame stepping and paused seeks must use the selected frame exactly.
        position = sampled
    elseif running and clock.running then
        if sampled ~= clock.sampled then
            -- Correct clock drift gradually, rather than snapping to each new video
            -- sample and undoing the interpolation already shown on screen.
            position = position + math.max(-step * 0.05, math.min(step * 0.05, sampled - position))
        end
        -- A missing buffering notification cannot let comments run ahead indefinitely.
        position = math.max(clock.position, math.min(position, sampled + rate * 0.25))
    end
    clock.sampled, clock.position, clock.at, clock.rate, clock.running = sampled, position, now, rate, running
    return position
end

local function motion_time(position)
    if options.speedSyncPlayback or #speed_segments == 0 then return position end
    local low, high = 1, #speed_segments
    while low < high do
        local middle = math.ceil((low + high) / 2)
        if speed_segments[middle].position <= position then low = middle else high = middle - 1 end
    end
    local segment = speed_segments[low]
    return segment.motion + (position - segment.position) / segment.speed
end

local function reset_speed_clock()
    playback_speed = current_speed()
    speed_segments = {{position = 0, motion = 0, speed = playback_speed}}
end

local function text_width(text, font)
    -- Conservative Unicode widths. Overestimating is preferable to collisions or clipping through the next lane.
    local units = 0
    for character in text:gmatch('[%z\1-\127\194-\244][\128-\191]*') do
        units = units + (#character == 1 and (character == ' ' and 0.5 or 1) or 1.1)
    end
    return math.max(font, units * font * (options.bold and 1.1 or 1) + text_padding)
end

local function eligible(previous, start, comment_width, duration)
    if not previous then return true end
    local old_speed = (width + previous.width) / previous.duration
    local new_speed = (width + comment_width) / duration
    local earliest = previous.start + (previous.width + 12) / old_speed
    if new_speed > old_speed then
        earliest = math.max(earliest, previous.start + previous.duration - (width - 12) / new_speed)
    end
    return start >= earliest
end

local function rebuild()
    local layout_count = 0
    has_scrolling = false
    local font = font_size()
    local glyph_height = font_extent(font)
    local line = glyph_height + (options.densityMode == 1 and 2 or 8)
    local area = display_area()
    planned_font, planned_area = font, area
    maximum_duration = 16
    local rows = math.max(0, math.floor((area - 16) / line))
    local has_scroll, has_top, has_bottom = false, false, false
    for _, comment in ipairs(comments) do
        has_scroll = has_scroll or comment.mode == 1
        has_top = has_top or comment.mode == 5
        has_bottom = has_bottom or comment.mode == 4
    end
    -- 滚动轨道优先：小区域 + 大字号时（例如 25% 区域、默认 36 号字只剩两行），固定弹幕不能把
    -- 滚动弹幕整个挤掉。rows >= 3 保持原比例；rows == 2 只给固定弹幕一条独占行，rows == 1 时
    -- 顶/底与滚动共用唯一一行；防重叠时共用行仍须等待另一类型离开。
    local top_rows, bottom_rows, top_lanes, bottom_lanes = 0, 0, 0, 0
    if not has_scroll then
        top_rows = has_top and (has_bottom and math.ceil(rows / 2) or rows) or 0
        bottom_rows = has_bottom and rows - top_rows or 0
        top_lanes, bottom_lanes = top_rows, bottom_rows
    elseif rows > 0 then
        if rows >= 3 then
            top_rows = has_top and math.max(1, math.floor(rows / 5)) or 0
            bottom_rows = has_bottom and math.max(1, math.floor(rows / 5)) or 0
            if top_rows + bottom_rows > rows - 1 then
                bottom_rows = math.max(0, rows - 1 - top_rows)
                top_rows = math.max(0, rows - 1 - bottom_rows)
            end
            top_lanes, bottom_lanes = top_rows, bottom_rows
        elseif rows == 2 then
            -- 顶部占第一行；底部若存在，与滚动共用最后一排。
            top_rows = has_top and 1 or 0
            top_lanes = has_top and 1 or 0
            bottom_lanes = has_bottom and 1 or 0
        else
            -- 只剩一行：滚动占着它，顶/底各允许共用这一行。
            top_lanes = has_top and 1 or 0
            bottom_lanes = has_bottom and 1 or 0
        end
    end
    local scroll_rows = has_scroll and math.max(0, rows - top_rows - bottom_rows) or 0
    if has_scroll and rows > 0 then scroll_rows = math.max(1, scroll_rows) end
    -- 底部的行号从「最后一排往上数」。共用时按实际轨道数让到最后一排，与滚动的最后一排重合。
    local bottom_offset = rows - math.max(bottom_rows, bottom_lanes)
    local lanes = {scroll = {}, top = {}, bottom = {}}
    local row_owners = {}
    local reuse = {scroll = 0, top = 0, bottom = 0}
    local allow_overlap = not options.preventOverlap or options.densityMode == 2
    local measured_key = table.concat({tostring(font), options.fontFamily, tostring(options.bold)}, ':')
    local endings = {}
    for _, comment in ipairs(comments) do
        local media_start = comment.time + options.delay
        local start = motion_time(media_start)
        -- Compact the bounded density queue in place instead of allocating one table per comment.
        local kept = 0
        for index = 1, #endings do
            if endings[index] > start then kept = kept + 1; endings[kept] = endings[index] end
        end
        for index = #endings, kept + 1, -1 do endings[index] = nil end
        if #endings < options.density then
            if comment.measured_key ~= measured_key then
                comment.measured_width = text_width(comment.text, font)
                comment.measured_font = font
                comment.measured_key = measured_key
            end
            local comment_width = comment.measured_width
            local duration = 6 / options.speed
            if comment.mode == 1 then
                duration = bilibili_duration(physical_width, comment_width * physical_height / 720) / options.speed
            end
            local lane_set, count, offset, kind
            if comment.mode == 1 then lane_set, count, offset, kind = lanes.scroll, scroll_rows, top_rows, 'scroll'
            elseif comment.mode == 5 then lane_set, count, offset, kind = lanes.top, top_lanes, 0, 'top'
            else lane_set, count, offset, kind = lanes.bottom, bottom_lanes, bottom_offset, 'bottom' end
            local chosen
            for lane = 1, count do
                local previous = lane_set[lane]
                local owner = row_owners[offset + lane]
                local shared_free = allow_overlap or not owner or owner.mode == comment.mode
                    or owner.start + owner.duration <= start
                local free = comment.mode == 1 and eligible(previous, start, comment_width, duration)
                    or comment.mode ~= 1 and (not previous or previous.start + previous.duration <= start)
                if free and shared_free then
                    chosen = lane
                    break
                end
            end
            if not chosen and allow_overlap and count > 0 then
                chosen = reuse[kind] % count + 1
                reuse[kind] = reuse[kind] + 1
            end
            if chosen then
                has_scrolling = has_scrolling or comment.mode == 1
                comment.escaped_text = comment.escaped_text or escape(comment.text)
                layout_count = layout_count + 1
                local entry = layout[layout_count] or {}
                entry.start, entry.duration, entry.width, entry.mode = start, duration, comment_width, comment.mode
                entry.media_start = media_start
                entry.row = offset + chosen
                entry.y, entry.text, entry.color = 8 + (offset + chosen - 1) * line, comment.escaped_text, comment.color
                entry.clip_top, entry.clip_bottom = math.max(0, entry.y - 4), math.min(area, entry.y + glyph_height)
                lane_set[chosen] = entry
                row_owners[entry.row] = entry
                layout[layout_count] = entry
                endings[#endings + 1] = start + duration
                maximum_duration = math.max(maximum_duration, duration)
            end
        end
    end
    for index = #layout, layout_count + 1, -1 do layout[index] = nil end
    sync_display_cadence()
end

local function cancel_resize()
    pending_resize = nil
    if resize_timer then resize_timer:kill(); resize_timer = nil end
end

local function virtual_canvas_width()
    local w, h = mp.get_osd_size()
    if not finite(w) or not finite(h) or w <= 0 or h <= 0 then return nil end
    local value = math.floor(w / h * 720 + 0.5)
    return finite(value) and value > 0 and value or nil, h, w
end

local function canvas_changed(value, canvas_height, latest_physical_width)
    return math.abs(width - value) > 1
        or math.abs(physical_width - (latest_physical_width or physical_width)) > 1
        or math.abs(planned_font - font_size(canvas_height)) > 0.01
end

local function settle_resize(request)
    -- A killed timeout may already have been dispatched. It cannot rebuild a successor file/transfer.
    if pending_resize ~= request or not loaded or request.file ~= serial or request.transfer ~= transfer then return end
    -- Sample once more at the boundary, including paused/temporarily unavailable canvases.
    local latest, canvas_height, latest_physical_width = virtual_canvas_width()
    if not latest or not canvas_changed(latest, canvas_height, latest_physical_width) then cancel_resize(); return end
    if math.abs(request.width - latest) > 1 or request.height ~= canvas_height
        or math.abs(request.physical_width - latest_physical_width) > 1 then
        request.width, request.height, request.physical_width, request.changed = latest, canvas_height, latest_physical_width, mp.get_time()
    end
    local due = math.min(request.changed + resize_quiet_seconds, request.started + resize_max_seconds)
    local remaining = due - mp.get_time()
    if remaining > 0 then
        resize_timer = mp.add_timeout(remaining, function() settle_resize(request) end)
        return
    end
    pending_resize, resize_timer = nil, nil
    width, physical_height, physical_width = request.width, request.height, request.physical_width
    rebuild()
    render()
end

local function request_resize(value, canvas_height, latest_physical_width)
    if not canvas_changed(value, canvas_height, latest_physical_width) then cancel_resize(); return end
    local now = mp.get_time()
    if pending_resize then
        if math.abs(pending_resize.width - value) > 1 or pending_resize.height ~= canvas_height
            or math.abs(pending_resize.physical_width - latest_physical_width) > 1 then
            pending_resize.width, pending_resize.height, pending_resize.physical_width, pending_resize.changed = value, canvas_height, latest_physical_width, now
        end
        return
    end
    local request = {width = value, height = canvas_height, physical_width = latest_physical_width,
        started = now, changed = now, file = serial, transfer = transfer}
    pending_resize = request
    resize_timer = mp.add_timeout(resize_quiet_seconds, function() settle_resize(request) end)
end

local function lower_bound(time)
    local low, high = 1, #layout + 1
    while low < high do
        local middle = math.floor((low + high) / 2)
        if layout[middle].start < time then low = middle + 1 else high = middle end
    end
    return low
end

render = function(force_resize)
    check_display_cadence()
    local position = media_position()
    if not loaded or not options.show or not finite(position) then draw_overlay(true); return end
    local virtual_width, canvas_height, latest_physical_width = virtual_canvas_width()
    if not virtual_width then return end
    if force_resize == true then
        cancel_resize()
        if canvas_changed(virtual_width, canvas_height, latest_physical_width) then
            width, physical_height, physical_width = virtual_width, canvas_height, latest_physical_width
            rebuild()
        end
    else request_resize(virtual_width, canvas_height, latest_physical_width) end
    if #layout == 0 then draw_overlay(true); return end
    -- Follow the canvas immediately; keep lane planning until 150 ms quiet (at most 500 ms per batch).
    -- Seeking and new/configured transfers bypass that delay; no full scan is needed for an ordinary seek.
    height = 720
    local ass = {}
    local font = font_size(canvas_height)
    local glyph_height = font_extent(font)
    local line = glyph_height + (options.densityMode == 1 and 2 or 8)
    local rows = math.max(0, math.floor((planned_area - 16) / line))
    local transition = math.abs(font - planned_font) > 0.01 or math.abs(virtual_width - width) > 1
    local occupied = transition and options.preventOverlap and options.densityMode ~= 2 and {} or nil
    local motion = motion_time(position)
    local style = border_styles[options.borderStyle]
    local pixel = height / canvas_height
    local alpha = math.floor((100 - options.opacity) * 255 / 100 + 0.5)
    local appearance = string.format('\\fn%s\\fs%.2f\\b%d\\bord%.3f\\blur%.3f\\shad%.3f\\q2\\alpha&H%02X&',
        options.fontFamily, font, options.bold and 1 or 0, style.border * pixel, style.blur * pixel, style.shadow * pixel, alpha)
    if style.shadow > 0 then
        -- ASS blends the offset shadow under the letters. Soften it to match the browser's broader drop shadow.
        local shadow_alpha = math.floor(255 - (255 - alpha) * 0.5 + 0.5)
        appearance = appearance .. string.format('\\4a&H%02X&', shadow_alpha)
    end
    for index = lower_bound(motion - maximum_duration), #layout do
        local entry = layout[index]
        if entry.start > motion then break end
        local elapsed = motion - entry.start
        if elapsed >= 0 and elapsed < entry.duration and entry.row <= rows then
            -- The full schedule stays deferred, but visible lane geometry follows the new font now.
            -- Cached widths have a constant padding; scale only their text part until the rebuild.
            local entry_width = (entry.width - text_padding) * font / planned_font + text_padding
            local x = entry.mode == 1 and virtual_width - elapsed * (virtual_width + entry_width) / entry.duration or virtual_width / 2
            local left, right = entry.mode == 1 and x or x - entry_width / 2,
                entry.mode == 1 and x + entry_width or x + entry_width / 2
            local y = 8 + (entry.row - 1) * line
            -- A taller font or changed aspect can invalidate a previously safe scroll gap.
            -- Check only the bounded visible entries; the 40,000-comment schedule still rebuilds once.
            if not occupied or not occupied[entry.row] or left >= occupied[entry.row] + 12 then
                if occupied then occupied[entry.row] = right end
                local alignment = entry.mode == 1 and 7 or 8
                local color = entry.color
                local red, green, blue = math.floor(color / 65536), math.floor(color / 256) % 256, color % 256
                local edge = color == 0 and 'FFFFFF' or '000000'
                -- Clip to the selected area, including strokes/fallback glyphs with unusual metrics.
                ass[#ass + 1] = string.format('{\\an%d\\pos(%.2f,%.2f)%s\\clip(0,%.2f,%.2f,%.2f)\\1c&H%02X%02X%02X&\\3c&H%s&\\4c&H%s&}%s',
                    alignment, x, y, appearance, math.max(0, y - 4), virtual_width, math.min(planned_area, y + glyph_height),
                    blue, green, red, edge, edge, entry.text)
            end
        end
    end
    overlay.res_x, overlay.res_y, overlay.data = virtual_width, height, table.concat(ass, '\n')
    draw_overlay(false)
end

local function sync_timer()
    if not timer then return end
    sync_display_cadence()
    if loaded and options.show and #layout > 0 and advancing() then
        if not timer:is_enabled() then
            frame_deadline = mp.get_time() + frame_interval
            timer.timeout = frame_interval
            timer:resume()
        end
    else
        timer:kill()
        frame_deadline = nil
    end
    render()
end

local function reset(preserve_clock)
    cancel_resize()
    if preserve_clock ~= true then release_display_cadence() end
    comments, layout, transfer = {}, {}, nil
    has_scrolling = false
    if preserve_clock ~= true then speed_segments, media_clock = {}, nil end
    options.show = false
    draw_overlay(true)
    if timer then timer:kill() end
    frame_deadline = nil
end

local function current(file, id)
    return loaded and tonumber(file) == serial and transfer and tostring(id) == transfer
end

local function announce_ready()
    mp.commandv('script-message', 'momoka-danmaku-ready', tostring(serial))
end

mp.register_script_message('momoka-danmaku-ping', function()
    if loaded then announce_ready() end
end)

local function valid_monitor_height(value)
    return finite(value) and value >= 480 and value <= 10000
end

local function update_host_window(big, monitor_height, revision)
    -- A background command or transfer can arrive after a newer window notification.
    if not finite(revision) or revision ~= math.floor(revision) or revision <= host_window_revision
        or (monitor_height ~= 0 and not valid_monitor_height(monitor_height)) then return false end
    host_window_big, host_monitor_height, host_window_revision = big, monitor_height ~= 0 and monitor_height or nil, revision
    return true
end

mp.register_script_message('momoka-danmaku-window-form', function(value, monitor_height, revision)
    if (value == 'yes' or value == 'no')
        and update_host_window(value == 'yes', tonumber(monitor_height), tonumber(revision)) then render(true) end
end)

mp.register_script_message('momoka-danmaku-begin', function(file, id, json)
    local number = tonumber(id)
    if not loaded or tonumber(file) ~= serial or not finite(number) or number ~= math.floor(number)
        or number <= highest_transfer or #json > 4096 then return end
    local value = utils.parse_json(json)
    if type(value) ~= 'table' then return end
    -- Same-file appearance/filter transfers replace data without rewinding ongoing motion.
    -- File boundaries already discarded this owner; changing sync mode resets it.
    local preserve_clock = #speed_segments > 0 and options.speedSyncPlayback == (value.speedSyncPlayback ~= false)
    reset(preserve_clock)
    highest_transfer = number
    transfer = tostring(id)
    options = {show = value.show == true, opacity = clamp(value.opacity, 10, 100, default_opacity),
        fontSize = clamp(value.fontSize, 20, 64, 36), speed = clamp(value.speed, 0.5, 2, 1),
        area = clamp(value.area, 25, 100, 50), density = math.floor(clamp(value.density, 10, 100, 40)),
        delay = clamp(value.delay, -300, 300, 0), scaleWithWindow = value.scaleWithWindow ~= false,
        avoidSubtitles = value.avoidSubtitles == true, preventOverlap = value.preventOverlap ~= false,
        speedSyncPlayback = value.speedSyncPlayback ~= false, fontFamily = font_family(value.fontFamily),
        bold = value.bold == true,
        borderStyle = (value.borderStyle == 0 or value.borderStyle == 2) and value.borderStyle or default_border_style,
        densityMode = (value.densityMode == 1 or value.densityMode == 2) and value.densityMode or 0,
        preserveVideoSync = value.preserveVideoSync == true}
    update_host_window(value.windowFormBig == true, value.monitorHeight, value.windowRevision)
    if not preserve_clock then reset_speed_clock() end
end)

mp.register_script_message('momoka-danmaku-chunk', function(file, id, json)
    if not current(file, id) or #json > 300000 then return end
    local entries = utils.parse_json(json)
    if type(entries) ~= 'table' then return end
    for _, entry in ipairs(entries) do
        if #comments >= 40000 then break end
        if type(entry) == 'table' and finite(entry.time) and entry.time >= 0 and entry.time <= 86400
            and (entry.mode == 1 or entry.mode == 4 or entry.mode == 5)
            and finite(entry.color) and entry.color >= 0 and entry.color <= 16777215 and entry.color == math.floor(entry.color)
            and type(entry.text) == 'string' and #entry.text > 0 and #entry.text <= 1200 then
            -- Cached derived values belong to this accepted text, never to fields supplied in JSON.
            entry.measured_font, entry.measured_width, entry.measured_key, entry.escaped_text = nil, nil, nil, nil
            comments[#comments + 1] = entry
        end
    end
end)

mp.register_script_message('momoka-danmaku-commit', function(file, id)
    if not current(file, id) then return end
    table.sort(comments, function(left, right)
        if left.time ~= right.time then return left.time < right.time end
        -- 同时到达时先给滚动排轨，固定类型不能占满小区域的唯一滚动行。
        return left.mode == 1 and right.mode ~= 1
    end)
    cancel_resize()
    local canvas_width, canvas_height, latest_physical_width = virtual_canvas_width()
    width, physical_height, physical_width = canvas_width or width, canvas_height or physical_height,
        latest_physical_width or physical_width
    rebuild()
    sync_timer()
    mp.commandv('script-message', 'momoka-danmaku-loaded', tostring(serial) .. ':' .. transfer .. ':' .. tostring(#comments))
end)

mp.register_script_message('momoka-danmaku-clear', function(file, id)
    local number = tonumber(id)
    if tonumber(file) == serial and finite(number) and number >= highest_transfer then
        highest_transfer = number
        reset(true)
        release_display_cadence()
    end
end)

timer = mp.add_periodic_timer(frame_interval, function()
    render()
    if not timer:is_enabled() then frame_deadline = nil; return end
    -- mpv's periodic timers rearm from the late dispatch time, not their original
    -- deadline (270367e8af, player/lua/defaults.lua process_timers). Preserve the
    -- display grid instead: draw only now, skip missed slots and rearm in the future.
    local now = mp.get_time()
    local deadline = frame_deadline or now
    frame_deadline = deadline + math.max(1, math.floor((now - deadline) / frame_interval) + 1) * frame_interval
    timer:kill()
    timer.timeout = math.max(0.0001, frame_deadline - now)
    timer:resume()
end)
timer:kill()
local function sync_refresh_rate()
    local fps = mp.get_property_number('display-fps')
    display_fps, measured_fps = fps, mp.get_property_number('estimated-display-fps')
    check_display_cadence()
    if not finite(fps) or fps < 24 then fps = measured_fps end
    if not finite(fps) or fps < 24 then fps = 60 end
    local interval = 1 / math.min(fps, 480)
    if math.abs(frame_interval - interval) < 0.000001 then return end
    timer:kill()
    frame_interval, frame_deadline, timer.timeout = interval, nil, interval
    sync_timer()
end
mp.observe_property('display-fps', 'number', sync_refresh_rate)
mp.observe_property('estimated-display-fps', 'number', sync_refresh_rate)
for _, property in ipairs({'video-sync', 'interpolation', 'vf', 'user-data/momoka-danmaku-cadence-blocked',
    'user-data/momoka-danmaku-cadence-pending'}) do
    mp.observe_property(property, 'native', sync_display_cadence)
end
mp.observe_property('speed', 'number', function()
    cadence_sample, cadence_next_check = nil, nil
    local value = current_speed()
    local position = media_position()
    if not loaded or options.speedSyncPlayback or value == playback_speed then playback_speed = value; return end
    if not finite(position) then return end
    local motion = motion_time(position)
    while #speed_segments > 0 and speed_segments[#speed_segments].position >= position do
        speed_segments[#speed_segments] = nil
    end
    speed_segments[#speed_segments + 1] = {position = position, motion = motion, speed = value}
    playback_speed = value
    rebuild()
    sync_timer()
end)
local function subtitles_changed()
    if not loaded or not options.avoidSubtitles or display_area() == planned_area then return end
    rebuild()
    sync_timer()
end
for _, property in ipairs({'sid', 'sub-visibility', 'secondary-sid', 'secondary-sub-visibility'}) do
    mp.observe_property(property, 'native', subtitles_changed)
end
for _, property in ipairs({'pause', 'paused-for-cache', 'core-idle'}) do
    mp.observe_property(property, 'bool', sync_timer)
end
mp.observe_property('time-pos', 'number', function() if not advancing() then render() end end)
mp.observe_property('osd-dimensions', 'native', render)
mp.observe_property('fullscreen', 'bool', function() render(true) end)
mp.observe_property('window-maximized', 'bool', function() render(true) end)
mp.observe_property('display-height', 'number', function(_, monitor_height)
    -- The native player can move independently of the Shell window.
    if not valid_monitor_height(monitor_height) or monitor_height == native_monitor_height then return end
    native_monitor_height = monitor_height
    if not host_monitor_height then render(true) end
end)
mp.register_event('seek', function()
    media_clock, cadence_sample = nil, nil
    if loaded and not options.speedSyncPlayback then reset_speed_clock(); rebuild() end
    render(true)
end)
mp.register_event('playback-restart', function() media_clock, cadence_sample = nil, nil; sync_timer() end)
mp.register_event('start-file', function()
    shutting_down = false
    serial = serial + 1; highest_transfer = 0; loaded = false; reset(); cadence_suppressed = false
    -- A file boundary retires any host transaction that deferred the old release.
    -- Discard its restore right before unblocking observers for the successor.
    restore_present_rate(display_cadence)
    display_cadence, cadence_sample, cadence_next_check = nil, nil, nil
    mp.set_property_native('user-data/momoka-danmaku-cadence-active', false)
    mp.set_property_native('user-data/momoka-danmaku-cadence-pending', false)
    mp.set_property_native('user-data/momoka-danmaku-cadence-blocked', false)
end)
mp.register_event('file-loaded', function()
    -- 启动装配晚于 start-file 时序号可能还是 0；宿主契约只接受正整数。
    serial = math.max(serial, 1)
    loaded = true
    announce_ready()
end)
mp.register_event('end-file', function() loaded = false; reset() end)
mp.register_event('shutdown', function()
    shutting_down, draw_pending = true, nil
    loaded = false
    reset()
    -- Do not leave final cleanup waiting on a callback after this client exits.
    overlay:remove()
end)

-- 脚本比文件打开更晚才跑到这里时（旧装载路径、宿主重装或顺序变化），start-file 已经错过，
-- 不会有下一次 file-loaded 来补。按播放器当前状态补一次初始化，主动把文件序号交给宿主。
local path = mp.get_property_native('path')
if not loaded and type(path) == 'string' and path ~= ''
    and mp.get_property_native('idle-active', true) == false then
    serial = math.max(serial, 1)
    loaded = true
    announce_ready()
end
