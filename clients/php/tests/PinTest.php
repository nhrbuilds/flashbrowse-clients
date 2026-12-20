<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Asset;
use Nhrbuilds\Flashbrowse\Exception\DependencyException;
use Nhrbuilds\Flashbrowse\Pin;
use PHPUnit\Framework\Attributes\Test;

/**
 * The pin: the release this package drives, and the digests that make it safe
 * to run.
 */
final class PinTest extends TestCase
{
    #[Test]
    public function the_bundled_pin_is_the_release_this_client_drives(): void
    {
        $pin = Pin::bundled();

        // The tag is read from the bundled pin rather than written here, so a
        // re-pin does not need a test edit; what this case guards is that the
        // package ships a pin that parses and names this repository.
        self::assertStringStartsWith('v', $pin->tag);
        self::assertSame(ltrim($pin->tag, 'v'), $pin->version);
        self::assertSame('nhrbuilds/flashbrowse', $pin->repository);
        self::assertSame(40, strlen($pin->commit));
    }

    #[Test]
    public function every_published_platform_has_an_asset(): void
    {
        $pin = Pin::bundled();

        self::assertNotNull($pin->assetFor('linux', 'x86_64'));
        self::assertNotNull($pin->assetFor('linux', 'aarch64'));
        self::assertNotNull($pin->assetFor('macos', 'x86_64'));
        self::assertNotNull($pin->assetFor('macos', 'aarch64'));
        self::assertNotNull($pin->assetFor('windows', 'x86_64'));
    }

    #[Test]
    public function an_unpublished_platform_has_none(): void
    {
        self::assertNull(Pin::bundled()->assetFor('linux', 'riscv64'));
        self::assertNull(Pin::bundled()->assetFor('plan9', 'x86_64'));
    }

    #[Test]
    public function the_windows_asset_carries_an_exe_and_a_zip(): void
    {
        $asset = Pin::bundled()->assetFor('windows', 'x86_64');
        self::assertInstanceOf(Asset::class, $asset);
        self::assertSame('flashbrowse.exe', $asset->executable);
        self::assertSame('zip', $asset->format);
    }

    #[Test]
    public function the_linux_assets_record_a_glibc_floor_and_the_others_do_not(): void
    {
        $pin = Pin::bundled();

        self::assertNotNull($pin->assetFor('linux', 'x86_64')?->minGlibc);
        self::assertNull($pin->assetFor('macos', 'x86_64')?->minGlibc);
    }

    #[Test]
    public function an_archive_is_downloaded_from_the_release_page(): void
    {
        $pin = Pin::bundled();
        $asset = $pin->assetFor('linux', 'x86_64');
        self::assertInstanceOf(Asset::class, $asset);

        self::assertSame(
            'https://github.com/nhrbuilds/flashbrowse/releases/download/' . $pin->tag . '/' . $asset->name,
            $pin->archiveUrl($asset),
        );
    }

    #[Test]
    public function a_mirror_replaces_the_release_page(): void
    {
        $pin = Pin::bundled();
        $asset = $pin->assetFor('linux', 'x86_64');
        self::assertInstanceOf(Asset::class, $asset);

        self::assertSame('https://mirror.example.com/fb/' . $asset->name, $pin->archiveUrl($asset, 'https://mirror.example.com/fb/'));
        self::assertSame('https://mirror.example.com/fb/' . $asset->name, $pin->archiveUrl($asset, 'https://mirror.example.com/fb'));
    }

    #[Test]
    public function an_empty_mirror_falls_back_to_the_release_page(): void
    {
        $pin = Pin::bundled();
        $asset = $pin->assetFor('linux', 'x86_64');
        self::assertInstanceOf(Asset::class, $asset);

        self::assertStringStartsWith('https://github.com/', $pin->archiveUrl($asset, ''));
    }

    #[Test]
    public function a_pin_that_is_not_json_is_refused(): void
    {
        $this->expectException(DependencyException::class);
        $this->expectExceptionMessage('not valid JSON');
        Pin::fromJson('not json');
    }

    #[Test]
    public function a_pin_without_assets_is_refused(): void
    {
        $this->expectException(DependencyException::class);
        $this->expectExceptionMessage('lists no assets');
        Pin::fromJson((string) json_encode(['tag' => 'v1', 'version' => '1', 'assets' => []]));
    }

    #[Test]
    public function a_pin_without_a_tag_is_refused(): void
    {
        $this->expectException(DependencyException::class);
        $this->expectExceptionMessage('no tag or version');
        Pin::fromJson((string) json_encode([
            'tag' => '',
            'version' => '1',
            'assets' => [['name' => 'a', 'os' => 'linux', 'arch' => 'x86_64']],
        ]));
    }

    #[Test]
    public function a_pin_that_is_not_an_object_is_refused(): void
    {
        $this->expectException(DependencyException::class);
        Pin::fromJson('[1, 2, 3]');
    }

    #[Test]
    public function a_missing_pin_file_is_refused(): void
    {
        $this->expectException(DependencyException::class);
        $this->expectExceptionMessage('could not be read');
        Pin::fromFile($this->work . '/no-such-pin.json');
    }
}
