<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Tests;

use Nhrbuilds\Flashbrowse\Exception\VerificationException;
use Nhrbuilds\Flashbrowse\Internal\Archive;
use PHPUnit\Framework\Attributes\Test;

/**
 * Reading the executable out of a release archive.
 *
 * The archives here are built by ArchiveBuilder from the bytes under test, so a
 * case about a damaged archive is a damaged archive and not a constant compared
 * with itself.
 */
final class ArchiveTest extends TestCase
{
    private const BINARY = "#!/usr/bin/env php\n<?php echo 'released';\n";

    #[Test]
    public function a_tar_gz_archive_yields_the_executable(): void
    {
        $archive = ArchiveBuilder::tarGz(['flashbrowse' => self::BINARY, 'README.md' => 'notes']);

        self::assertSame(self::BINARY, (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract($archive));
    }

    #[Test]
    public function a_member_with_a_long_name_is_read_through_its_gnu_header(): void
    {
        $name = str_repeat('a-long-directory-name/', 6) . 'flashbrowse';
        $archive = ArchiveBuilder::tarGz([$name => self::BINARY], longNames: true);

        self::assertSame(self::BINARY, (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract($archive));
    }

    #[Test]
    public function a_tar_gz_without_the_executable_is_refused(): void
    {
        $archive = ArchiveBuilder::tarGz(['README.md' => 'notes']);

        $this->expectException(VerificationException::class);
        $this->expectExceptionMessage('carries no file named flashbrowse');
        (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract($archive);
    }

    #[Test]
    public function a_corrupt_gzip_is_refused(): void
    {
        $this->expectException(VerificationException::class);
        $this->expectExceptionMessage('not a readable tar.gz archive');
        (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract('this is not gzip at all');
    }

    #[Test]
    public function a_truncated_tar_stream_is_refused(): void
    {
        $archive = substr(ArchiveBuilder::tarGz(['flashbrowse' => str_repeat('x', 5000)]), 0, 40);

        $this->expectException(VerificationException::class);
        (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract($archive);
    }

    #[Test]
    public function a_zip_entry_that_is_stored_is_read(): void
    {
        $archive = ArchiveBuilder::zip(['flashbrowse.exe' => self::BINARY], 0);

        self::assertSame(self::BINARY, (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract($archive));
    }

    #[Test]
    public function a_zip_entry_that_is_deflated_is_read(): void
    {
        $payload = str_repeat(self::BINARY, 50);
        $archive = ArchiveBuilder::zip(['docs/notes.txt' => 'skip me', 'flashbrowse.exe' => $payload], 8);

        self::assertSame($payload, (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract($archive));
    }

    #[Test]
    public function a_zip_without_the_executable_is_refused(): void
    {
        $archive = ArchiveBuilder::zip(['notes.txt' => 'nothing']);

        $this->expectException(VerificationException::class);
        $this->expectExceptionMessage('carries no file named flashbrowse.exe');
        (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract($archive);
    }

    #[Test]
    public function a_file_that_is_not_a_zip_is_refused(): void
    {
        $this->expectException(VerificationException::class);
        $this->expectExceptionMessage('not a readable zip archive');
        (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract("PK\x03\x04 but then nothing");
    }

    #[Test]
    public function a_zip_with_a_damaged_central_directory_is_refused(): void
    {
        $archive = ArchiveBuilder::zip(['flashbrowse.exe' => self::BINARY]);
        $corrupted = substr_replace($archive, 'XXXX', strlen($archive) - 30, 4);

        $this->expectException(VerificationException::class);
        (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract($corrupted);
    }

    #[Test]
    public function a_zip_with_an_unsupported_compression_method_is_refused(): void
    {
        $archive = ArchiveBuilder::zip(['flashbrowse.exe' => self::BINARY], 12);

        $this->expectException(VerificationException::class);
        $this->expectExceptionMessage('unsupported method');
        (new Archive('a.zip', 'zip', 'flashbrowse.exe'))->extract($archive);
    }

    #[Test]
    public function the_format_decides_the_reader(): void
    {
        // A zip holding a tar.gz reader's name must not be read as a tar.gz.
        $archive = ArchiveBuilder::zip(['flashbrowse' => self::BINARY]);

        self::assertSame(self::BINARY, (new Archive('a.zip', 'zip', 'flashbrowse'))->extract($archive));
        $this->expectException(VerificationException::class);
        (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract($archive);
    }

    #[Test]
    public function an_empty_archive_is_refused(): void
    {
        $this->expectException(VerificationException::class);
        (new Archive('a.tar.gz', 'tar.gz', 'flashbrowse'))->extract('');
    }
}
