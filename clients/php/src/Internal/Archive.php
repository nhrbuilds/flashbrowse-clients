<?php

declare(strict_types=1);

namespace Nhrbuilds\Flashbrowse\Internal;

use Nhrbuilds\Flashbrowse\Exception\VerificationException;

/**
 * Reads the executable out of a release archive.
 *
 * Both formats are parsed here rather than through an extension, because
 * PharData refuses a gzip compressed tar whose file name does not end in
 * ".tar.gz" (and the pin's name is a promise, not a guarantee), and because
 * ext-zip is not part of a default install. The only extension this needs is
 * zlib, which is.
 *
 * The whole archive is already verified against the pin's length and digest
 * before it reaches this class, so a shape error here means a release asset
 * that is not the archive its name promises, and it is reported as a
 * verification failure.
 */
final class Archive
{
    /** The block size of the tar format. */
    private const TAR_BLOCK = 512;

    public function __construct(
        private readonly string $name,
        private readonly string $format,
        private readonly string $executable,
    ) {
    }

    /**
     * The bytes of the executable inside the archive.
     *
     * @throws VerificationException When the archive cannot be read or does not
     *                               carry the executable.
     */
    public function extract(string $archive): string
    {
        return $this->format === 'zip' ? $this->extractZip($archive) : $this->extractTarGz($archive);
    }

    private function extractTarGz(string $archive): string
    {
        $tar = @gzdecode($archive);
        if ($tar === false || $tar === '') {
            throw new VerificationException(sprintf('%s is not a readable tar.gz archive', $this->name));
        }
        $offset = 0;
        $length = strlen($tar);
        $longName = null;
        while ($offset + self::TAR_BLOCK <= $length) {
            $header = substr($tar, $offset, self::TAR_BLOCK);
            if (trim($header, "\0") === '') {
                break;
            }
            $headerName = rtrim(substr($header, 0, 100), "\0");
            $size = $this->tarSize(substr($header, 124, 12));
            $type = substr($header, 156, 1);
            $prefix = rtrim(substr($header, 345, 155), "\0");
            $dataOffset = $offset + self::TAR_BLOCK;
            if ($dataOffset + $size > $length) {
                throw new VerificationException(sprintf('%s is truncated inside the tar stream', $this->name));
            }
            if ($type === 'L') {
                // GNU long name: the next header's name lives in this entry.
                $longName = rtrim(substr($tar, $dataOffset, $size), "\0");
                $offset = $dataOffset + $this->pad($size);
                continue;
            }
            if ($type === 'x' || $type === 'g' || $type === 'K') {
                // PAX headers describe the next entry; the executable is a plain
                // file whose name is already ASCII.
                $offset = $dataOffset + $this->pad($size);
                continue;
            }
            $name = $longName ?? ($prefix === '' ? $headerName : $prefix . '/' . $headerName);
            $longName = null;
            if (($type === '0' || $type === "\0") && basename($name) === $this->executable) {
                return substr($tar, $dataOffset, $size);
            }
            $offset = $dataOffset + $this->pad($size);
        }

        throw new VerificationException(sprintf('%s carries no file named %s', $this->name, $this->executable));
    }

    private function extractZip(string $archive): string
    {
        $length = strlen($archive);
        $eocd = strrpos($archive, "PK\x05\x06");
        if ($eocd === false || $eocd + 22 > $length) {
            throw new VerificationException(sprintf('%s is not a readable zip archive', $this->name));
        }
        $entries = unpack('ventries', substr($archive, $eocd + 10, 2));
        $size = unpack('Vsize', substr($archive, $eocd + 12, 4));
        $offset = unpack('Voffset', substr($archive, $eocd + 16, 4));
        $cursor = (int) ($offset['offset'] ?? 0);
        $remaining = (int) ($entries['entries'] ?? 0);
        $directoryEnd = $cursor + (int) ($size['size'] ?? 0);
        while ($remaining-- > 0 && $cursor + 46 <= $directoryEnd) {
            if (substr($archive, $cursor, 4) !== "PK\x01\x02") {
                throw new VerificationException(sprintf('%s has a damaged zip central directory', $this->name));
            }
            $method = unpack('vmethod', substr($archive, $cursor + 10, 2))['method'];
            $compressed = unpack('Vsize', substr($archive, $cursor + 20, 4))['size'];
            $uncompressed = unpack('Vsize', substr($archive, $cursor + 24, 4))['size'];
            $nameLength = unpack('vlength', substr($archive, $cursor + 28, 2))['length'];
            $extraLength = unpack('vlength', substr($archive, $cursor + 30, 2))['length'];
            $commentLength = unpack('vlength', substr($archive, $cursor + 32, 2))['length'];
            $localOffset = unpack('Voffset', substr($archive, $cursor + 42, 4))['offset'];
            $entryName = substr($archive, $cursor + 46, $nameLength);
            $cursor += 46 + $nameLength + $extraLength + $commentLength;
            if (basename($entryName) !== $this->executable) {
                continue;
            }
            if (substr($archive, $localOffset, 4) !== "PK\x03\x04") {
                throw new VerificationException(sprintf('%s has a damaged zip local header for %s', $this->name, $entryName));
            }
            $localNameLength = unpack('vlength', substr($archive, $localOffset + 26, 2))['length'];
            $localExtraLength = unpack('vlength', substr($archive, $localOffset + 28, 2))['length'];
            $dataOffset = $localOffset + 30 + $localNameLength + $localExtraLength;
            if ($dataOffset + $compressed > $length) {
                throw new VerificationException(sprintf('%s is truncated inside the zip stream', $this->name));
            }
            $payload = substr($archive, $dataOffset, $compressed);
            if ($method === 0) {
                return $payload;
            }
            if ($method === 8) {
                $inflated = @gzinflate($payload);
                if ($inflated === false || strlen($inflated) !== $uncompressed) {
                    throw new VerificationException(sprintf('%s carries a deflated %s that cannot be inflated', $this->name, $this->executable));
                }

                return $inflated;
            }
            throw new VerificationException(sprintf('%s compresses %s with an unsupported method', $this->name, $entryName));
        }

        throw new VerificationException(sprintf('%s carries no file named %s', $this->name, $this->executable));
    }

    /**
     * The size field of a tar header, in octal or GNU base 256.
     */
    private function tarSize(string $field): int
    {
        if ($field === '') {
            return 0;
        }
        $first = ord($field[0]);
        if (($first & 0x80) !== 0) {
            $value = 0;
            foreach (str_split($field) as $index => $character) {
                $byte = ord($character);
                if ($index === 0) {
                    $byte &= 0x7F;
                }
                $value = ($value << 8) | $byte;
            }

            return $value;
        }
        $trimmed = trim($field, " \0");

        return $trimmed === '' ? 0 : (int) octdec($trimmed);
    }

    private function pad(int $size): int
    {
        $remainder = $size % self::TAR_BLOCK;

        return $remainder === 0 ? $size : $size + self::TAR_BLOCK - $remainder;
    }
}
