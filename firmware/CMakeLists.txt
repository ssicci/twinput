cmake_minimum_required(VERSION 3.16)
include($ENV{IDF_PATH}/tools/cmake/project.cmake)

# One lock file per chip: the component manager rewrites the lock for the target it builds (the S3 build pulls
# led_strip, the C3 build does not). The S3 keeps the original name, which CI uses.
if(NOT IDF_TARGET STREQUAL "esp32s3")
    idf_build_set_property(DEPENDENCIES_LOCK "${CMAKE_CURRENT_LIST_DIR}/dependencies.lock.${IDF_TARGET}")
endif()

project(twinput_dongle)
