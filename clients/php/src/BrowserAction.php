<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse;

/**
 * The interaction `act` performs.
 */
enum BrowserAction: string
{
    case Click = 'click';
    case Tap = 'tap';
    case DoubleClick = 'double_click';
    case RightClick = 'right_click';
    case DragAndDrop = 'drag_and_drop';
    case Fill = 'fill';
    case Hover = 'hover';
    case PressKey = 'press_key';
    case Scroll = 'scroll';
    case Select = 'select';
    case Upload = 'upload';
}
