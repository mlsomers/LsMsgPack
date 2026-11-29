package lsmsgpack.explorer

import java.io.IOException
import java.io.RandomAccessFile
import java.nio.file.Path

/**
 * The bytes of the data the hex view shows, by offset in the data: what is on screen is read when it is painted,
 * so a file does not have to be in memory (the inspector reads it by itself).
 */
interface ByteSource : AutoCloseable {
  val length: Long

  /** Reads up to [count] bytes at [offset] into [buffer], returns how many there were. */
  fun read(offset: Long, buffer: ByteArray, count: Int): Int

  override fun close() {}
}

class ArrayByteSource(val bytes: ByteArray) : ByteSource {
  override val length: Long get() = bytes.size.toLong()

  override fun read(offset: Long, buffer: ByteArray, count: Int): Int {
    if (offset < 0 || offset >= bytes.size)
      return 0
    val n = minOf(count.toLong(), bytes.size - offset).toInt()
    System.arraycopy(bytes, offset.toInt(), buffer, 0, n)
    return n
  }
}

/**
 * A file read in pages of 64 KiB, the last few are kept (painting asks for the same rows again and again).
 * Opened when first read, closed with the editor. A file that changed on disk is read again by the editor (a new source).
 */
class FileByteSource(private val path: Path) : ByteSource {
  private var file: RandomAccessFile? = null
  private val pages = LinkedHashMap<Long, ByteArray>(16, 0.75f, true)
  private var fileLength = -1L

  override val length: Long
    @Synchronized get() {
      if (fileLength < 0)
        fileLength = try {
          open().length()
        } catch (_: IOException) {
          0
        }
      return fileLength
    }

  @Synchronized
  override fun read(offset: Long, buffer: ByteArray, count: Int): Int {
    var done = 0
    try {
      while (done < count) {
        val position = offset + done
        if (position >= length)
          break
        val page = page(position / PageSize)
        val inPage = (position % PageSize).toInt()
        val n = minOf(count - done, page.size - inPage)
        if (n <= 0)
          break
        System.arraycopy(page, inPage, buffer, done, n)
        done += n
      }
    } catch (_: IOException) {
      // e.g. the file was deleted: the rest is shown empty, the editor reads it again
    }
    return done
  }

  private fun page(number: Long): ByteArray {
    pages[number]?.let { return it }
    val raf = open()
    val start = number * PageSize
    val size = minOf(PageSize.toLong(), raf.length() - start).toInt().coerceAtLeast(0)
    val page = ByteArray(size)
    raf.seek(start)
    raf.readFully(page)
    pages[number] = page
    if (pages.size > KeptPages)
      pages.remove(pages.keys.first())
    return page
  }

  private fun open(): RandomAccessFile {
    file?.let { return it }
    val opened = RandomAccessFile(path.toFile(), "r")
    file = opened
    return opened
  }

  @Synchronized
  override fun close() {
    pages.clear()
    try {
      file?.close()
    } catch (_: IOException) {
    }
    file = null
  }

  private companion object {
    const val PageSize = 64 * 1024
    const val KeptPages = 16
  }
}
